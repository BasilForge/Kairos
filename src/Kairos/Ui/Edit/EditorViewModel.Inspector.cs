using System.Globalization;
using System.Windows;
using Kairos.App;
using Kairos.Engine.Captions;
using Kairos.Engine.Edit;
using TextEffect = Kairos.Engine.Edit.TextEffect;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- the inspector

    public InspectorPage Page => _mode switch
    {
        EditMode.Draw => InspectorPage.Line,
        EditMode.Shapes => InspectorPage.Shape,
        EditMode.Blur => InspectorPage.Blur,
        EditMode.Crop => InspectorPage.Crop,
        EditMode.Transitions => InspectorPage.Transition,
        _ => SelectedItems switch
        {
            [] when ChosenTrack >= 0 => InspectorPage.Track,
            // Nothing chosen: Advanced shows a clip's facts and no controls (its video bar is pressed for its effects, its
            // library adds); Simple's tiles act on the whole clip, and a picture has no video bar to press.
            [] => _parts.Count > 0 ? InspectorPage.Part : IsAdvanced && !IsPicture ? InspectorPage.Facts : InspectorPage.Clip,
            [SoundItem] => InspectorPage.Track,
            var items when items.All(i => i is TextItem) => InspectorPage.Text,
            var items when items.All(i => i is StrokeItem) => InspectorPage.Line,
            var items when items.All(i => i is ShapeItem) => InspectorPage.Shape,
            var items when items.All(i => i is BlurItem) => InspectorPage.Blur,
            var items when items.All(i => i is ImageItem) => InspectorPage.Image,
            var items when items.All(i => i is EffectItem) => InspectorPage.Effect,
            var items when items.All(i => i is VideoItem) => InspectorPage.VideoItem,
            _ => InspectorPage.Mixed,
        },
    };

    public bool IsClipPage => Page == InspectorPage.Clip;
    public bool IsFactsPage => Page == InspectorPage.Facts;
    public bool IsPartPage => Page == InspectorPage.Part;
    public bool IsTrackPage => Page == InspectorPage.Track;
    public bool IsTextPage => Page == InspectorPage.Text;
    public bool IsLinePage => Page == InspectorPage.Line;
    public bool IsShapePage => Page == InspectorPage.Shape;
    public bool IsBlurPage => Page == InspectorPage.Blur;
    public bool IsMixedPage => Page == InspectorPage.Mixed;
    public bool IsTransitionPage => Page == InspectorPage.Transition;
    public bool HasNoCuts => !HasCuts;
    /// <summary>A chosen track's app logo, beside its page's title.</summary>
    public System.Windows.Media.ImageSource? PageLogo => Page == InspectorPage.Track && ChosenSound == null && ChosenTrack >= 0 && ChosenTrack < ClipTracks.Count ? ClipTracks[ChosenTrack].Mark : null;
    public bool HasPageLogo => PageLogo != null;
    public bool HasNoPageLogo => PageLogo == null;
    public bool IsCropPage => Page == InspectorPage.Crop;
    public bool IsImagePage => Page == InspectorPage.Image;

    /// <summary>The inspector's heading: what it is about; one item: its layer's name, as the timeline shows it.</summary>
    public string PageTitle
    {
        get
        {
            var items = SelectedItems;
            return Page switch
            {
                not (InspectorPage.Crop or InspectorPage.Transition) when items is [var one] =>
                    Layers.NameOf(one),
                InspectorPage.Track => ChosenTrackName,
                InspectorPage.Transition => Text.Get("editor.add.transitions"),
                InspectorPage.Facts => Title,
                // A picture's: a clip's is Advanced's facts page, and Simple (whose panel is hidden) names its sheets after their tiles.
                InspectorPage.Clip => Text.Get("editor.page.picture"),
                InspectorPage.Part when Project.Kept.Count == 1 => Text.Get("editor.page.video"),
                InspectorPage.Part when _parts.Count == Project.Kept.Count => Text.Get("editor.page.allParts"),
                InspectorPage.Part => _parts.Count == 1 ? Text.Format("editor.page.part", _parts[0] + 1) : Text.Get("editor.page.parts"),
                InspectorPage.Text when items.All(i => i is TextItem { Group: not null }) =>
                    Text.Get(items.Count == 1 ? "editor.page.caption" : "editor.page.captions"),
                InspectorPage.Text => Text.Get(items.Count == 1 ? "editor.page.text" : "editor.page.texts"),
                InspectorPage.Line when _mode == EditMode.Draw => Text.Get("editor.page.draw"),
                InspectorPage.Line => Text.Get(items.Count == 1 ? "editor.page.line" : "editor.page.lines"),
                InspectorPage.Shape when _mode == EditMode.Shapes => Text.Get("editor.page.newShape"),
                InspectorPage.Shape => Text.Get(items.Count == 1 ? "editor.page.shape" : "editor.page.shapes"),
                InspectorPage.Blur => Text.Get("editor.page.blur"),
                InspectorPage.Crop => Text.Get("editor.page.crop"),
                InspectorPage.Image => Text.Get(items.Count == 1 ? "editor.page.image" : "editor.page.images"),
                InspectorPage.Effect => Text.Get("editor.lib.effects"),
                InspectorPage.VideoItem => Text.Get("editor.page.video"),
                _ => Text.Get("editor.page.mixed"),
            };
        }
    }

    /// <summary>The heading's Phosphor icon.</summary>
    public string PageGlyph => GlyphOf(Page, IsPicture, SelectedItems.All(i => i is TextItem { Group: not null }));

    /// <summary>A page's Phosphor icon: a clip's or a picture's, and captions' (all chosen are captions) apart from texts'.</summary>
    internal static string GlyphOf(InspectorPage page, bool picture, bool captions) => page switch
    {
        InspectorPage.Facts => "film-strip",
        InspectorPage.Clip => picture ? "image" : "film-strip",
        InspectorPage.Part => "film-strip",
        InspectorPage.Track => "speaker-high",
        InspectorPage.Transition => "intersect-three",
        InspectorPage.Text when captions => "closed-captioning",
        InspectorPage.Text => "text-t",
        InspectorPage.Line => "scribble",
        InspectorPage.Shape => "shapes",
        InspectorPage.Blur => "drop-half",
        InspectorPage.Crop => "crop",
        InspectorPage.Image => "image",
        InspectorPage.Effect => "sparkle",
        InspectorPage.VideoItem => "video",
        _ => "stack",
    };

    /// <summary>A few words under the heading: one item's kind and time, a part's time, how many are chosen, what the mode does.</summary>
    public string PageNote
    {
        get
        {
            int count = Page == InspectorPage.Part ? _parts.Count : _ids.Count;
            return Page switch
            {
                InspectorPage.Part when _parts.Count == 1 => PartTimes(_parts[0]),
                InspectorPage.Line when _mode == EditMode.Draw => Text.Get("editor.note.nextLine"),
                InspectorPage.Shape when _mode == EditMode.Shapes => Text.Get("editor.note.drag"),
                InspectorPage.Blur when _mode == EditMode.Blur => Text.Get("editor.note.dragBlur"),
                InspectorPage.Facts => Text.Get("editor.page.addNote"),
                InspectorPage.Clip or InspectorPage.Crop => "",
                not InspectorPage.Transition when SelectedItems is [var one] => ItemNote(one),
                _ when count > 1 => Text.Format("editor.note.chosen", count),
                _ => "",
            };
        }
    }

    /// <summary>
    /// One item's kind and where its bar is on the edit ("Text · 0:02.5 – 0:06.0"; a picture has no time). The times are held
    /// left to right, so they read the same inside Arabic.
    /// </summary>
    string ItemNote(EditItem item)
    {
        string kind = Text.Get(item switch
        {
            TextItem { Group: not null } => "editor.page.caption",
            TextItem => "editor.page.text",
            StrokeItem => "editor.page.line",
            ShapeItem => "editor.page.shape",
            BlurItem => "editor.page.blur",
            ImageItem => "editor.page.image",
            EffectItem => "editor.page.effect",
            VideoItem => "editor.page.video",
            _ => "editor.add.sound",
        });
        return HasTimeline && TimelineMath.ItemBars(Project).FirstOrDefault(b => b.Item.Id == item.Id) is { } bar
            ? kind + " · " + LeftToRight($"{TimeText.Clock(bar.Start, tenths: true)} – {TimeText.Clock(bar.End, tenths: true)}")
            : kind;
    }

    /// <summary>
    /// Times held left to right between two left-to-right marks (U+200E): a range reads the same inside Arabic. Not LRE … PDF,
    /// which WPF's text layout ignores.
    /// </summary>
    static string LeftToRight(string times) => (char)0x200E + times + (char)0x200E;

    /// <summary>The facts page's lines: the clip's size and rate, the edit's length and how many parts it is in; what is not known is left out.</summary>
    public IReadOnlyList<Fact> Facts
    {
        get
        {
            var facts = new List<Fact>();
            if (SourceWidth > 0)
                facts.Add(new(Text.Get("export.resolution"), FormattableString.Invariant($"{SourceWidth} × {Math.Round(SourceWidth / _aspect)}")));
            if (_sourceFps > 0)
                facts.Add(new(Text.Get("quality.fps"), FormattableString.Invariant($"{Math.Round(_sourceFps)} ") + Text.Get("unit.fps")));
            facts.Add(new(Text.Get("editor.transition.seconds"), TimeText.Clock(Project.OutputDuration)));
            facts.Add(new(Text.Get("editor.page.parts"), Project.Kept.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            return facts;
        }
    }

    /// <summary>One line of help under the settings (empty: none).</summary>
    public string PageHint => Page switch
    {
        InspectorPage.Facts => "", // its header says it: one line, no more
        InspectorPage.Part when _mode == EditMode.Zoom => "", // how to draw the zoom is the Zoom tab's alone (ZoomHint), not under Speed
        InspectorPage.Part => Text.Get("editor.hint.part"),
        InspectorPage.Line when _mode == EditMode.Draw => Text.Get("editor.hint.draw"),
        InspectorPage.Blur when _mode == EditMode.Blur => "", // a drag makes a new box: moving one comes after (the note says drag)
        InspectorPage.Blur => Text.Get("editor.hint.blur"),
        InspectorPage.Image => Text.Get("editor.hint.image"),
        InspectorPage.Effect => Text.Get("editor.hint.effect"),
        InspectorPage.VideoItem => Text.Get("editor.hint.over"),
        InspectorPage.Mixed => Text.Get("editor.hint.mixed"),
        _ => "",
    };

    /// <summary>The brush page has a Done button (the line tools stay until it is pressed).</summary>
    public bool ShowsModeDone => _mode is EditMode.Draw or EditMode.Crop or EditMode.Zoom or EditMode.Transitions;

    // ---------------------------------------------------------------- Advanced's tabs: the Video page's and the Text page's

    /// <summary>The tab chosen on each kind of page, kept for the session (another part pressed keeps the Colour tab).</summary>
    readonly Dictionary<InspectorPage, InspectorTab> _tabs = [];

    /// <summary>
    /// The page's tabs (none: its sections show one under another); a picture's text has no Motion (no time to move in), a silent
    /// clip's video no Sound (nothing to set). HasSound and HasTimeline are fixed for the editor's life, so Page's raise covers it.
    /// </summary>
    public IReadOnlyList<InspectorTab> PageTabs =>
        [.. InspectorSections.Tabs(Page).Where(t => (t != InspectorTab.Motion || HasTimeline) && (t != InspectorTab.Sound || HasSound))];

    /// <summary>The page's tab, its first until another is chosen; a tab the page has not is ignored.</summary>
    public InspectorTab Tab
    {
        get => _tabs.TryGetValue(Page, out var tab) ? tab : PageTabs.FirstOrDefault();
        set
        {
            if (!PageTabs.Contains(value) || value == Tab)
                return;
            _tabs[Page] = value;
            Raise();
            Raise(nameof(PageSections));
        }
    }

    /// <summary>The section templates Advanced's panel shows: those of the page's tab.</summary>
    public IReadOnlyList<string> PageSections
    {
        get
        {
            var sections = InspectorSections.For(Page, HasTransform, Tab, PartZoomed, keyed: Posed is { Keys.Count: > 0 });
            // A screenshot is saved as a picture, drawn as the canvas draws it: nothing mixes a blend there.
            return IsPicture ? [.. sections.Where(s => s != "BlendSection")] : sections;
        }
    }

    /// <summary>
    /// The Zoom tab with no zoom made: in the zoom tool, how to draw one on the chosen part; a part chosen outside it, nothing (its
    /// section's button starts the tool); no part chosen (Simple's Zoom sheet), how to start.
    /// </summary>
    // In the tool an area drawn zooms the part playing even with none chosen (ZoomTo): how to draw, never to choose one.
    public string ZoomHint => IsZoomMode ? Text.Get("editor.hint.zoom") : !IsPartPage ? Text.Get("editor.zoomHint") : "";

    /// <summary>
    /// A split clip without every part chosen: Advanced's Video page links to all of them in its header, Simple's timeline card
    /// in its own (Simple has no names column to press), gone while the open sheet already acts on every part (WholeClipShown).
    /// </summary>
    public bool ShowsAllParts => (IsAdvanced ? Page == InspectorPage.Part : HasTimeline && !WholeClipShown) && Project.Kept.Count > 1 && _parts.Count < Project.Kept.Count;

    /// <summary>Simple's open sheet acts on the whole clip with nothing chosen (Speed, Colors, Sound): the timeline tints every part.</summary>
    public bool WholeClipShown => !IsAdvanced && _tool is { } t && SimpleSheet.ActsOnWholeClip(t, Page);

    string PartTimes(int index)
    {
        if (index >= Project.Kept.Count)
            return "";
        var part = Project.Kept[index];
        double from = Project.ToOutput(part.Start), to = Project.ToOutput(part.End);
        return LeftToRight($"{TimeText.Clock(Math.Min(from, to))} – {TimeText.Clock(Math.Max(from, to))}");
    }

    void RaisePage()
    {
        RaiseEffect();
        foreach (string name in new[] { nameof(Page), nameof(IsClipPage), nameof(IsFactsPage), nameof(IsPartPage), nameof(IsTrackPage), nameof(IsTextPage), nameof(IsLinePage),
                     nameof(IsShapePage), nameof(IsBlurPage), nameof(IsMixedPage), nameof(IsCropPage), nameof(PageTitle), nameof(PageNote), nameof(PageGlyph),
                     nameof(PageHint), nameof(ShowsModeDone), nameof(PartZoomed), nameof(ZoomShown), nameof(HasWords), nameof(Words), nameof(WordsSource), nameof(TextPlace), nameof(PartSpeed),
                     nameof(PartSpeedSlider), nameof(PartSpeedLabel), nameof(PartLookStrength), nameof(ClipSpeed), nameof(ClipSpeedSlider),
                     nameof(ClipSpeedLabel), nameof(IsTransitionPage), nameof(HasNoCuts), nameof(PageLogo), nameof(HasPageLogo), nameof(HasNoPageLogo), nameof(CanNameTrack), nameof(PartRamp), nameof(CanRampPart),
                     nameof(IsImagePage), nameof(ShowsFollow), nameof(PartFollows), nameof(SheetSections), nameof(PageTabs), nameof(Tab), nameof(PageSections),
                     nameof(ShowsAllParts), nameof(WholeClipShown), nameof(ColoursHeading), nameof(ZoomHint) })
            Raise(name);
        RaiseMotion();
        RaiseTransform();
        RaiseFades(); // another sound or track chosen on the same page: its own fades and cleaning show
        RaiseOver();
        RaiseLayers();
        RaiseCleaning();
        foreach (var track in PartTracks)
            track.Refresh();
        RefreshChoices();
    }

    void RaiseAll()
    {
        Raise(nameof(Project));
        Raise(nameof(TitleNote)); // the edit's length
        Raise(nameof(Facts));
        Raise(nameof(TimelineZoomStep)); // the edit's length sets how far the slider zooms
        Raise(nameof(Look));
        Raise(nameof(LookStrength));
        Raise(nameof(AllLevel));
        Raise(nameof(AllLabel));
        foreach (var track in ClipTracks)
            track.Refresh();
        RefreshSources();
        Raise(nameof(CaptionsMade));
        Raise(nameof(AsksToStart));
        Raise(nameof(SelectedItem));
        Raise(nameof(SelectedItems));
        Raise(nameof(SelectedParts));
        Raise(nameof(ChosenMarker));
        Raise(nameof(AddedSounds));
        RaiseFrame();
        RaisePage();
    }

    // ---------------------------------------------------------------- palettes and choices

    internal static readonly string[] Palette = ["#FFFFFF", "#F48BA4", "#FFD54A", "#FF5A5A", "#3DDC84", "#4FC3F7", "#111111"];
    static readonly double[] SpeedSteps = [0.25, 0.5, 1, 1.5, 2, 3];
    public IReadOnlyList<SwatchChoice> TextSwatches { get; }
    public IReadOnlyList<SwatchChoice> PenSwatches { get; }
    public IReadOnlyList<SwatchChoice> ShapeSwatches { get; }
    public IReadOnlyList<SwatchChoice> MixedSwatches { get; }
    public IReadOnlyList<FontChoice> Fonts { get; }
    public IReadOnlyList<LookChoice> Looks { get; }
    public IReadOnlyList<SpeedChoice> Speeds { get; }

    static IReadOnlyList<SwatchChoice> Swatches(Action<string> choose, string current, string[]? palette = null)
    {
        var list = (palette ?? Palette).Select(hex => new SwatchChoice(hex, choose)).ToList();
        list.ForEach(s => s.Refresh(current));
        return list;
    }

    void RefreshChoices()
    {
        foreach (var s in TextSwatches ?? [])
            s.Refresh(_textColor);
        foreach (var s in PenSwatches ?? [])
            s.Refresh(_penColor);
        foreach (var s in ShapeSwatches ?? [])
            s.Refresh(_shapeColor);
        string mixed = SelectedItems.Select(ColorOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
            ? SelectedItems.Select(ColorOf).OfType<string>().First() : "";
        foreach (var s in MixedSwatches ?? [])
            s.Refresh(mixed);
        foreach (var f in Fonts ?? [])
            f.Refresh(_textFont);
        foreach (var l in Looks ?? [])
            l.Refresh(Project.Look);
        foreach (var l in PartLooks ?? [])
            l.Refresh(FirstPart?.Look ?? Project.Look);
        foreach (var s in Speeds ?? [])
            s.Refresh(PartSpeed);
        foreach (var s in ClipSpeeds ?? [])
            s.Refresh(ClipSpeed);
    }

    static string? ColorOf(EditItem item) => item switch
    {
        TextItem t => t.ColorHex,
        StrokeItem s => s.ColorHex,
        ShapeItem s => s.ColorHex,
        _ => null,
    };

    // ---------------------------------------------------------------- text settings (the chosen texts, or the next new one)

    string _textColor = "#FFFFFF", _penColor = "#F48BA4", _shapeColor = "#F48BA4";
    double _textSize = 0.06, _penThickness = 0.008, _shapeThickness = 0.008;
    TextEffect _textEffect = TextEffect.Box;
    string _textFont = TextFonts.DefaultFor(Text.Language); // Latin and Cyrillic texts start in Montserrat, Arabic and Chinese in Segoe UI
    ShapeKind _shapeKind = ShapeKind.Arrow;

    // A setting changes only that on every chosen text: each keeps its other choices.
    public string TextColor { get => _textColor; set { _textColor = value; Raise(); RefreshChoices(); RestyleTexts("color", t => t with { ColorHex = value }); } }
    public double TextSize { get => _textSize; set { _textSize = value; Raise(); RestyleTexts("size", t => t with { SizeRel = value }); } }
    public TextEffect TextEffect { get => _textEffect; set { _textEffect = value; Raise(); RestyleTexts("effect", t => t with { Effect = value }); } }

    public string TextFont
    {
        get => _textFont;
        set
        {
            _textFont = TextFonts.For(value).Key;
            Raise();
            RefreshChoices();
            RestyleTexts("font", t => t with { Font = _textFont });
        }
    }

    /// <summary>One text chosen: its words can be typed in the inspector.</summary>
    public bool HasWords => _mode == EditMode.None && SelectedItems is [TextItem];

    /// <summary>
    /// Under a caption's words, the sound track it was heard in: "From the game" for the game's (a character's line is
    /// quick to tell), else the track's name. Empty for a typed text.
    /// </summary>
    public string WordsSource => HasWords && SelectedItems is [TextItem { Group: not null, Source: { } key }]
        ? Engine.Captions.CaptionSource.FromGame(key) ? Text.Get("editor.captions.fromGame") : CaptionSources.FirstOrDefault(c => c.Key == key)?.Name ?? ""
        : "";

    public string Words
    {
        get => SelectedItems is [TextItem t] ? t.Text : "";
        set
        {
            if (SelectedItems is not [TextItem t] || value == t.Text)
                return;
            // The same kind of step as typing on the picture: a new text and its words are one step to undo.
            Amend("text:" + t.Id, Project.With(Refit(t with { Text = value }, t)));
        }
    }

    /// <summary>Where the chosen texts stand: "top", "middle" or "bottom" (centred across); setting it moves them all there.</summary>
    public string TextPlace
    {
        get
        {
            if (SelectedItems.OfType<TextItem>().FirstOrDefault() is not { } t)
                return "";
            double centre = t.Box.Y + t.Box.Height / 2;
            return centre < 0.34 ? "top" : centre > 0.66 ? "bottom" : "middle";
        }
        set
        {
            RestyleTexts("place", t => Placed(t, value));
            Raise();
        }
    }

    static TextItem Placed(TextItem t, string place)
    {
        double w = Math.Min(1, t.Box.Width), h = Math.Min(1, t.Box.Height);
        double y = place switch
        {
            "top" => Captions.BottomMargin,
            "middle" => (1 - h) / 2,
            _ => 1 - Captions.BottomMargin - h,
        };
        return t with { Box = new Rect((1 - w) / 2, Math.Clamp(y, 0, Math.Max(0, 1 - h)), w, h) };
    }

    void RestyleTexts(string what, Func<TextItem, TextItem> change)
    {
        var texts = SelectedItems.OfType<TextItem>().ToList();
        var project = Project;
        foreach (var text in texts)
        {
            var styled = Refit(change(text), text);
            if (styled != text)
                project = project.With(styled);
        }
        if (!ReferenceEquals(project, Project))
            Amend($"style:{what}:{ChoiceKey}", project);
    }

    string ChoiceKey => string.Join(",", _ids);

    // ---------------------------------------------------------------- lines and shapes (the chosen ones, or the next one)

    /// <summary>The brush: in the Draw mode it is for the next line only; with lines chosen it changes them.</summary>
    public string PenColor { get => _penColor; set { _penColor = value; Raise(); RefreshChoices(); RestyleLines(); } }
    public double PenThickness { get => _penThickness; set { _penThickness = value; Raise(); RestyleLines(); } }
    public string ShapeColor { get => _shapeColor; set { _shapeColor = value; Raise(); RefreshChoices(); RestyleShapes(); } }
    public double ShapeThickness { get => _shapeThickness; set { _shapeThickness = value; Raise(); RestyleShapes(); } }
    public ShapeKind ShapeKind { get => _shapeKind; set { _shapeKind = value; Raise(); RestyleShapes(); } }

    void RestyleLines()
    {
        if (_mode == EditMode.Draw)
            return; // the next line's brush: no line drawn before changes
        Restyle<StrokeItem>("line", s => s with { ColorHex = _penColor, ThicknessRel = _penThickness });
    }

    void RestyleShapes()
    {
        if (_mode == EditMode.Shapes)
            return;
        Restyle<ShapeItem>("shape", s => s with { ColorHex = _shapeColor, ThicknessRel = _shapeThickness, Kind = _shapeKind });
    }

    void Restyle<T>(string what, Func<T, T> change) where T : EditItem
    {
        var project = Project;
        foreach (var item in SelectedItems.OfType<T>())
        {
            var next = change(item);
            if (next != item)
                project = project.With(next);
        }
        if (!ReferenceEquals(project, Project))
            Amend($"style:{what}:{ChoiceKey}", project);
    }

    /// <summary>Several kinds chosen: one colour for all that have one.</summary>
    public string MixedColor
    {
        get => "";
        set
        {
            var project = Project;
            foreach (var item in SelectedItems)
            {
                EditItem next = item switch
                {
                    TextItem t => t with { ColorHex = value },
                    StrokeItem s => s with { ColorHex = value },
                    ShapeItem s => s with { ColorHex = value },
                    _ => item,
                };
                if (next != item)
                    project = project.With(next);
            }
            if (!ReferenceEquals(project, Project))
                Amend("style:mixed:" + ChoiceKey, project);
            RefreshChoices();
        }
    }

    /// <summary>The settings show the first chosen thing of each kind as it is (without changing it).</summary>
    void LoadStyle()
    {
        var items = SelectedItems;
        if (items.OfType<TextItem>().FirstOrDefault() is { } t)
        {
            (_textColor, _textSize, _textEffect, _textFont) = (t.ColorHex, t.SizeRel, t.Effect, TextFonts.For(t.Font).Key);
            Raise(nameof(TextColor));
            Raise(nameof(TextSize));
            Raise(nameof(TextEffect));
            Raise(nameof(TextFont));
        }
        if (items.OfType<StrokeItem>().FirstOrDefault() is { } s)
        {
            (_penColor, _penThickness) = (s.ColorHex, s.ThicknessRel);
            Raise(nameof(PenColor));
            Raise(nameof(PenThickness));
        }
        if (items.OfType<ShapeItem>().FirstOrDefault() is { } shape)
        {
            (_shapeColor, _shapeThickness, _shapeKind) = (shape.ColorHex, shape.ThicknessRel, shape.Kind);
            Raise(nameof(ShapeColor));
            Raise(nameof(ShapeThickness));
            Raise(nameof(ShapeKind));
        }
        RefreshChoices();
    }

    // ---------------------------------------------------------------- the chosen parts (speed and sound of their own)

    ClipSpan? FirstPart => _parts.Count > 0 && _parts[0] < Project.Kept.Count ? Project.Kept[_parts[0]] : null;

    public double PartSpeed
    {
        get => FirstPart?.Speed ?? 1;
        set => ChangeParts("speed", k => k with { Speed = Math.Round(value, 2) });
    }

    /// <summary>The speed slider, 0..1 for 0.25×..4× with 1× in the middle.</summary>
    public double PartSpeedSlider
    {
        get => (Math.Log2(PartSpeed) + 2) / 4;
        set => PartSpeed = Math.Pow(2, Math.Clamp(value, 0, 1) * 4 - 2);
    }

    public string PartSpeedLabel => PartSpeed.ToString("0.0#", CultureInfo.InvariantCulture) + "×";

    /// <summary>The chosen parts' speed eases from and to the parts beside them (one undo step).</summary>
    public bool PartRamp
    {
        get => _parts.Count > 0 && _parts.All(i => i < Project.Kept.Count && Project.Kept[i].Ramp);
        set => Apply(Project.WithParts(_parts, k => k with { Ramp = value }));
    }

    /// <summary>The switch shows for a chosen part that plays forward beside one that plays forward at another speed (or one already ramped).</summary>
    public bool CanRampPart => PartRamp || _parts.Any(i =>
    {
        var kept = Project.Kept;
        bool Forward(int j) => j >= 0 && j < kept.Count && kept[j].Hold == 0 && !kept[j].Reversed;
        return Forward(i) && (Forward(i - 1) && kept[i - 1].Speed != kept[i].Speed || Forward(i + 1) && kept[i + 1].Speed != kept[i].Speed);
    });

    // ---------------------------------------------------------------- the whole clip's speed (every part at once)

    /// <summary>The speed every part shares; NaN when they differ (no tile chosen then, and the label says so).</summary>
    public double ClipSpeed
    {
        get
        {
            var speeds = Project.Kept.Select(k => Math.Round(k.Speed, 2)).Distinct().ToList();
            return speeds.Count == 1 ? speeds[0] : double.NaN;
        }
        set
        {
            double speed = Math.Round(value, 2);
            var next = Project.WithParts(Enumerable.Range(0, Project.Kept.Count), k => k with { Speed = speed });
            if (!ReferenceEquals(next, Project))
                Amend("clip:speed", next);
        }
    }

    /// <summary>The whole clip's speed slider, 0..1 for 0.25×..4× with 1× in the middle (the middle when the parts differ).</summary>
    public double ClipSpeedSlider
    {
        get => double.IsNaN(ClipSpeed) ? 0.5 : (Math.Log2(ClipSpeed) + 2) / 4;
        set => ClipSpeed = Math.Pow(2, Math.Clamp(value, 0, 1) * 4 - 2);
    }

    public string ClipSpeedLabel => double.IsNaN(ClipSpeed) ? Text.Get("editor.speed.varies") : ClipSpeed.ToString("0.0#", CultureInfo.InvariantCulture) + "×";

    public IReadOnlyList<SpeedChoice> ClipSpeeds { get; }
    /// <summary>The chosen parts' own sound tracks (a one-track clip: its whole sound), each a share of the clip's level.</summary>
    public IReadOnlyList<SoundTrackView> PartTracks { get; }

    internal double PartTrackLevel(int track) => FirstPart?.Levels[track] ?? 1;

    internal void SetPartTrackLevel(int track, double level) => ChangeParts($"track{track}", k => k with { Levels = k.Levels.With(track, level) });

    /// <summary>The chosen parts' colour look (their own, or the clip's when they have none).</summary>
    public IReadOnlyList<LookChoice> PartLooks { get; }

    public double PartLookStrength
    {
        get => FirstPart is { Look: not null } part ? part.LookStrength : Project.LookStrength;
        set => ChangeParts("look", k => k with { Look = k.Look ?? Project.Look, LookStrength = Math.Clamp(value, 0, 1) });
    }

    void ChangeParts(string what, Func<ClipSpan, ClipSpan> change)
    {
        var next = Project.WithParts(_parts, change);
        if (!ReferenceEquals(next, Project))
            Amend($"part:{what}:{string.Join(",", _parts)}", next);
    }

    internal static string Percent(double level) => Math.Round(level * 100).ToString(CultureInfo.InvariantCulture) + "%";

    // ---------------------------------------------------------------- the whole clip: colours and sound (sliders amend one step)

    public ColourLook Look => Project.Look;

    /// <summary>The colours' heading, in capitals as the headings are: on a split clip it says they are all its parts' (the whole video's).</summary>
    public string ColoursHeading =>
        Text.Get(Project.Kept.Count > 1 ? "editor.colours.allParts" : "editor.colours").ToUpper(CultureInfo.GetCultureInfo(Text.Language));

    public double LookStrength
    {
        get => Project.LookStrength;
        set => Amend("look", Project with { LookStrength = Math.Clamp(value, 0, 1) });
    }

    /// <summary>The clip's own sound tracks (none for a one-track clip): the level and switch of each.</summary>
    public IReadOnlyList<SoundTrackView> ClipTracks { get; }

    internal double TrackLevel(int track) => Project.Sound.Tracks[track];

    internal void SetTrackLevel(int track, double level) =>
        Amend($"track{track}", Project with { Sound = Project.Sound with { Tracks = Project.Sound.Tracks.With(track, Level(level)) } });

    internal bool TrackMuted(int track) => Project.Sound.Tracks.Muted(track);

    internal void SetTrackMuted(int track, bool muted) =>
        Apply(Project with { Sound = Project.Sound with { Tracks = Project.Sound.Tracks.WithMuted(track, muted) } });

    /// <summary>A one-track clip's level.</summary>
    public double AllLevel { get => Project.Sound.All; set => Amend("all", Project with { Sound = Project.Sound with { All = Level(value) } }); }
    public string AllLabel => Percent(AllLevel);

    static double Level(double value) => Math.Clamp(value, 0, ClipSpan.MaxLevel);
}
