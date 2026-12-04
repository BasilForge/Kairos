using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The editor's two looks on one model: Simple's tiles and their sheets, Advanced's tool keys, and the look remembered.</summary>
public static class EditorLookTests
{
    static EditorViewModel Picture() =>
        new(EditProject.For(@"C:\Clips\b.png", 0), isPicture: true, EditorMode.Library, aspect: 2, audioStreams: 0);

    static BlurItem Blur() => new(Guid.NewGuid(), 0, 5, new System.Windows.Rect(0.1, 0.1, 0.2, 0.2));

    static TextItem Caption() =>
        new(Guid.NewGuid(), 1, 3, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box, "segoe", Guid.NewGuid());

    static string Names(IEnumerable<object> list) => string.Join(",", list);

    [Test]
    public static void Switching_the_look_keeps_the_edit_choice_playhead_and_undo()
    {
        Text.Language = "en";
        var vm = Video();
        Assert.Equal(EditorLook.Advanced, vm.EditorLayout, "Advanced until the window gives the remembered look");
        vm.PlayheadOutput = 3;
        vm.AddTextCommand.Execute(null);
        var (project, chosen, undo) = (vm.Project, vm.SelectedItems.Single().Id, vm.UndoCommand.CanExecute(null));
        vm.SetLayoutCommand.Execute(EditorLook.Simple);
        Assert.True(vm.IsSimple && !vm.IsAdvanced, "Simple");
        vm.SetLayoutCommand.Execute("Advanced"); // the name, as XAML gives it
        Assert.True(vm.IsAdvanced && !vm.IsSimple, "and back");
        Assert.True(ReferenceEquals(project, vm.Project), "the same edit");
        Assert.True(vm.SelectedItems is [TextItem t] && t.Id == chosen, "the same choice");
        Assert.Near(3, vm.PlayheadOutput, 1e-9, "the playhead stays");
        Assert.Equal(undo, vm.UndoCommand.CanExecute(null), "undo as it was");
        vm.UndoCommand.Execute(null);
        Assert.True(vm.Project.Items.Count == 0 && vm.Project.IsUnchanged, "one undo takes the text away: the switch added no step");
    }

    [Test]
    public static void Switching_to_simple_ends_a_mode_simple_has_no_tile_for()
    {
        var clip = Video();
        clip.EditMode = EditMode.Draw;
        clip.EditorLayout = EditorLook.Simple;
        Assert.Equal(EditMode.None, clip.EditMode, "a clip's Simple has no Draw tile: nothing invisible keeps drawing");
        clip.EditorLayout = EditorLook.Advanced;
        clip.EditMode = EditMode.Blur;
        clip.EditorLayout = EditorLook.Simple;
        Assert.Equal(EditMode.Blur, clip.EditMode, "Blur has a tile: it stays");

        var picture = Picture();
        picture.EditMode = EditMode.Draw;
        picture.EditorLayout = EditorLook.Simple;
        Assert.Equal(EditMode.Draw, picture.EditMode, "a picture's Simple has Draw: it stays");
    }

    [Test]
    public static void Switching_the_look_ends_the_step_in_progress()
    {
        var vm = Video();
        var start = vm.Project;
        vm.Amend("colours", vm.Project with { Adjust = vm.Project.Adjust with { Brightness = 0.2 } });
        vm.EditorLayout = EditorLook.Simple;
        vm.Amend("colours", vm.Project with { Adjust = vm.Project.Adjust with { Brightness = 0.4 } });
        Assert.Near(0.4, vm.Project.Adjust.Brightness, 1e-9, "the second change");
        vm.UndoCommand.Execute(null);
        Assert.Near(0.2, vm.Project.Adjust.Brightness, 1e-9, "one undo: back to the change before the switch, not merged with it");
        vm.UndoCommand.Execute(null);
        Assert.True(ReferenceEquals(start, vm.Project), "two undos bring back the start");
    }

    /// <summary>Nothing chosen says one line of guidance, in the facts page's header: no second hint under the facts, in either look.</summary>
    [Test]
    public static void Nothing_chosen_says_one_line_only()
    {
        Text.Language = "en";
        var vm = Video();
        Assert.True(vm.PageNote == "Click the video or a layer to change it" && vm.PageHint == "", "Advanced, nothing chosen: the header's line alone");
        vm.EditorLayout = EditorLook.Simple;
        Assert.Equal("", vm.PageHint, "Simple has no names column: no hint about it");
    }

    [Test]
    public static void A_tile_opens_its_sheet_and_again_closes_it()
    {
        var vm = Video();
        vm.EditorLayout = EditorLook.Simple;
        vm.OpenToolCommand.Execute(SimpleTool.Speed);
        Assert.True(vm.SimpleTool == SimpleTool.Speed && Names(vm.SheetSections) == "ClipSpeedSection", "Speed's sheet: the whole clip's speed");
        vm.OpenToolCommand.Execute(SimpleTool.Speed);
        Assert.True(vm.SimpleTool == null && vm.SheetSections.Count == 0, "the same tile again closes it");

        vm.OpenToolCommand.Execute(SimpleTool.Blur);
        Assert.True(vm.SimpleTool == SimpleTool.Blur && vm.EditMode == EditMode.Blur, "a tile with a mode starts it");
        vm.OpenToolCommand.Execute(SimpleTool.Blur);
        Assert.True(vm.SimpleTool == null && vm.EditMode == EditMode.None, "closing the sheet ends the mode its tile started");

        vm.OpenToolCommand.Execute(SimpleTool.Text);
        Assert.True(vm.SelectedItems is [TextItem] && vm.SimpleTool == SimpleTool.Text && Names(vm.SheetSections) == "TextWordsSection,TextMotionSection,TextPlaceSection",
            "Text with no text chosen adds one, and its sheet shows it");
        vm.OpenToolCommand.Execute(SimpleTool.Colors);
        Assert.True(vm.SelectedItems.Count == 0 && vm.SimpleTool == SimpleTool.Colors, "a tile that cannot act on the choice clears it");
    }

    [Test]
    public static void Escape_closes_the_sheet_before_the_mode_and_the_choice()
    {
        var vm = Video();
        var blur = Blur();
        vm.Apply(vm.Project.With(blur));
        vm.Select(blur);
        vm.EditorLayout = EditorLook.Simple; // the blur chosen: its sheet opens with the switch
        Assert.True(vm.SimpleTool == SimpleTool.Blur && vm.SelectedItem?.Id == blur.Id, "Blur's sheet edits the chosen blur");
        Assert.True(vm.KeyCommand("Escape"), "Esc is used");
        Assert.True(vm.SimpleTool == null && vm.EditMode == EditMode.None && vm.SelectedItem?.Id == blur.Id, "first the sheet: the blur is still chosen");
        vm.KeyCommand("Escape");
        Assert.True(vm.SelectedItems.Count == 0, "then the choice");

        vm.OpenToolCommand.Execute(SimpleTool.Blur);
        Assert.Equal(EditMode.Blur, vm.EditMode, "nothing chosen: the Blur tile starts its mode");
        vm.KeyCommand("Escape");
        Assert.True(vm.SimpleTool == null && vm.EditMode == EditMode.None, "Esc closes the sheet and ends the mode its tile started");
        bool closed = false;
        vm.Closed += () => closed = true;
        Assert.True(vm.KeyCommand("Escape") && !closed && !vm.AskingDiscard, "nothing left: Esc never leaves the editor (spec §2.2)");
    }

    [Test]
    public static void Choosing_opens_the_sheet_of_its_tile()
    {
        foreach (var page in Enum.GetValues<InspectorPage>())
            foreach (bool captions in new[] { true, false })
                foreach (SimpleTool? open in Enum.GetValues<SimpleTool>().Select(t => (SimpleTool?)t).Append(null))
                {
                    SimpleTool? expected = page switch
                    {
                        InspectorPage.Text => captions ? SimpleTool.Captions : SimpleTool.Text,
                        InspectorPage.Blur => SimpleTool.Blur,
                        InspectorPage.Track => SimpleTool.Sound,
                        // A part pressed is only chosen: an open sheet that acts on parts follows it (Sound: its own tracks, spec §6.2).
                        InspectorPage.Part => open is SimpleTool.Speed or SimpleTool.Colors or SimpleTool.Transitions or SimpleTool.Zoom or SimpleTool.Sound ? open : null,
                        InspectorPage.Line when open == SimpleTool.Draw => SimpleTool.Draw, // a picture's Draw tile keeps its lines
                        InspectorPage.Shape when open == SimpleTool.Shapes => SimpleTool.Shapes,
                        InspectorPage.Line or InspectorPage.Shape or InspectorPage.Image or InspectorPage.Mixed => SimpleTool.Item,
                        _ => open, // the whole clip (and a crop or transitions mode's own page): the open tile, unchanged
                    };
                    Assert.Equal(expected, SimpleSheet.ForChoice(page, captions, open), $"{page}, captions {captions}, {open?.ToString() ?? "none"} open");
                }

        // In the model: choosing in Simple opens the sheet of what is chosen.
        var vm = Video();
        var blur = Blur();
        var caption = Caption();
        vm.Apply(vm.Project.With(blur).With(caption));
        vm.EditorLayout = EditorLook.Simple;
        vm.Select(blur);
        Assert.Equal(SimpleTool.Blur, vm.SimpleTool, "a blur: Blur");
        vm.Select(caption);
        Assert.Equal(SimpleTool.Captions, vm.SimpleTool, "a caption: Captions");
        vm.SelectPart(0);
        Assert.Equal(null, vm.SimpleTool, "a part: only chosen (Captions cannot act on it, so it closes, and no other sheet opens)");
        vm.ChooseTrack(0, null);
        Assert.Equal(SimpleTool.Sound, vm.SimpleTool, "a track: Sound");
        vm.SelectPart(0);
        Assert.True(vm.SimpleTool == SimpleTool.Sound && Names(vm.SheetSections) == "PartSoundSection,AddedSoundsSection",
            "a part chosen with Music open: Music stays, with the part's own tracks");
        vm.OpenToolCommand.Execute(SimpleTool.Speed);
        vm.OpenToolCommand.Execute(SimpleTool.Sound);
        Assert.True(vm.SelectedParts.Count == 1 && Names(vm.SheetSections) == "PartSoundSection,AddedSoundsSection", "Music pressed keeps the chosen part");
    }

    [Test]
    public static void A_tile_lets_go_of_a_chosen_track()
    {
        var vm = Video();
        vm.EditorLayout = EditorLook.Simple;
        vm.ChooseTrack(0, null);
        vm.OpenToolCommand.Execute(SimpleTool.Speed);
        Assert.True(vm.ChosenTrack == -1 && vm.Page == InspectorPage.Clip && Names(vm.SheetSections) == "ClipSpeedSection",
            "Speed cannot act on a track: the track is let go, not left under the Speed sheet");
        vm.EditorLayout = EditorLook.Advanced;
        vm.ChooseTrack(0, null);
        vm.KeyCommand("Escape");
        Assert.True(vm.ChosenTrack == -1 && vm.Page == InspectorPage.Facts, "Esc lets go of a chosen track too");
    }

    sealed class CaptionsHere : ICaptionMaker
    {
        public bool Ready(string language) => true;
        public long DownloadBytes(string language) => 0;
        public Task Download(string language, IProgress<double> progress, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<Kairos.Engine.Captions.Caption>> Listen(string clip, IReadOnlyList<int> streams, string language, IProgress<double> progress,
            CancellationToken ct) => Task.FromResult<IReadOnlyList<Kairos.Engine.Captions.Caption>>([]);
    }

    [Test]
    public static void The_captions_tile_chooses_the_captions_made()
    {
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, EditorMode.Library, 16 / 9.0, 3, new CaptionsHere());
        vm.EditorLayout = EditorLook.Simple;
        vm.OpenToolCommand.Execute(SimpleTool.Captions);
        Assert.True(vm.ShowingIntro && vm.SimpleTool == SimpleTool.Captions, "no captions yet: today's captions flow");
        vm.NotNowCommand.Execute(null);
        vm.CloseSheet();
        var (a, b) = (Caption(), Caption());
        vm.Apply(vm.Project.With(a).With(b with { Group = a.Group }));
        vm.OpenToolCommand.Execute(SimpleTool.Captions);
        Assert.True(!vm.AskingRecaption && !vm.ShowingIntro && vm.SelectedItems.Count == 2
            && Names(vm.SheetSections) == "TextWordsSection,TextMotionSection,TextPlaceSection",
            "captions made: they are chosen and their sheet shows them, nothing asks to make them again");
    }

    [Test]
    public static void Opening_a_tile_is_the_same_whatever_mode_ran_before()
    {
        var picture = Picture();
        var text = Caption() with { Group = null };
        picture.Apply(picture.Project.With(text));
        picture.EditMode = EditMode.Crop;
        picture.Select(text);
        Assert.True(picture.EditMode == EditMode.Crop && picture.SelectedItems.Count == 1, "Crop keeps running with a text chosen (Advanced)");
        picture.EditorLayout = EditorLook.Simple;
        picture.OpenToolCommand.Execute(SimpleTool.Blur);
        Assert.True(picture.SelectedItems.Count == 0 && picture.EditMode == EditMode.Blur && Names(picture.SheetSections) == "BlurSection",
            "Blur lets go of the text the crop page hid, as it does with no mode running");
    }

    [Test]
    public static void The_sheet_shows_the_sections_of_its_tile()
    {
        foreach (var tool in Enum.GetValues<SimpleTool>())
            foreach (var page in Enum.GetValues<InspectorPage>())
            {
                string expected = (tool, page) switch
                {
                    (SimpleTool.Speed, InspectorPage.Part) => "PartHoldSection,PartSpeedSection",
                    (SimpleTool.Speed, _) => "ClipSpeedSection",
                    (SimpleTool.Text or SimpleTool.Captions, InspectorPage.Text) => "TextWordsSection,TextMotionSection,TextPlaceSection",
                    (SimpleTool.Text or SimpleTool.Captions, _) => "",
                    (SimpleTool.Zoom, InspectorPage.Part) => "ZoomLevelsSection,PartZoomSection",
                    (SimpleTool.Zoom, _) => "ZoomLevelsSection,ZoomHintSection",
                    (SimpleTool.Frame, _) => "FrameSection",
                    (SimpleTool.Colors, InspectorPage.Part) => "PartLookSection",
                    (SimpleTool.Colors, _) => "ClipLookSection,ClipColourSection",
                    (SimpleTool.Blur, InspectorPage.Blur) => "BlurSection",
                    (SimpleTool.Blur, _) => "",
                    (SimpleTool.Sound, InspectorPage.Track) => "TrackSection",
                    (SimpleTool.Sound, InspectorPage.Part) => "PartSoundSection,AddedSoundsSection",
                    (SimpleTool.Sound, _) => "ClipSoundSection,AddedSoundsSection",
                    (SimpleTool.Transitions, _) => "TransitionSection",
                    (SimpleTool.Crop, _) => "CropSection",
                    (SimpleTool.Draw, _) => "LineSection",
                    (SimpleTool.Shapes, _) => "ShapeSection",
                    (SimpleTool.Item, InspectorPage.Line) => "LineSection",
                    (SimpleTool.Item, InspectorPage.Shape) => "ShapeSection",
                    (SimpleTool.Item, InspectorPage.Image) => "ImageSection",
                    (SimpleTool.Item, InspectorPage.Mixed) => "MixedSection",
                    _ => "",
                };
                Assert.Equal(expected, Names(SimpleSheet.Sections(tool, page)), $"{tool} on {page}");
            }
    }

    [Test]
    public static void The_advanced_panel_shows_the_sections_of_the_choice()
    {
        Assert.Equal("Speed,Colour,Sound,Zoom", Names(InspectorSections.Tabs(InspectorPage.Part).Cast<object>()), "the video's tabs");
        Assert.Equal("Words,Motion,Place", Names(InspectorSections.Tabs(InspectorPage.Text).Cast<object>()), "a text's tabs");
        foreach (var page in Enum.GetValues<InspectorPage>().Except([InspectorPage.Part, InspectorPage.Text]))
            Assert.Equal(0, InspectorSections.Tabs(page).Count, $"{page}: no tabs, its sections one under another");
        foreach (bool transform in new[] { false, true })
            foreach (bool zoomed in new[] { false, true })
                foreach (var tab in Enum.GetValues<InspectorTab>())
                    foreach (var page in Enum.GetValues<InspectorPage>())
                    {
                        string boxed = transform ? "TransformSection," : "";
                        // A tab the page has not: its first tab.
                        var partTab = tab is InspectorTab.Speed or InspectorTab.Colour or InspectorTab.Sound or InspectorTab.Zoom ? tab : InspectorTab.Speed;
                        var textTab = tab is InspectorTab.Words or InspectorTab.Motion or InspectorTab.Place ? tab : InspectorTab.Words;
                        string expected = page switch
                        {
                            InspectorPage.Facts => "FactsSection",
                            InspectorPage.Clip => "ClipLookSection,ClipColourSection",
                            InspectorPage.Part => partTab switch
                            {
                                InspectorTab.Speed => "PartHoldSection,PartSpeedSection",
                                InspectorTab.Colour => "PartLookSection,ClipColourSection",
                                InspectorTab.Sound => "PartSoundSection,SoundHintSection",
                                _ => zoomed ? "PartZoomSection,ClipPictureSection" : "ZoomHintSection,ClipPictureSection",
                            },
                            InspectorPage.Text => textTab switch
                            {
                                InspectorTab.Words => "TextWordsSection",
                                InspectorTab.Motion => "TextMotionSection",
                                _ => boxed + "TextPlaceSection,BlendSection", // a text's place, then how it mixes with the picture
                            },
                            InspectorPage.Shape => boxed + "ShapeSection,BlendSection",
                            InspectorPage.Blur => boxed + "BlurSection",
                            InspectorPage.Image => boxed + "ImageSection,KeySection,MaskSection,BlendSection", // a picture: a colour removed from it, its mask, its blend
                            InspectorPage.VideoItem => boxed + "VideoItemSection,KeySection,MaskSection,BlendSection", // a video over the picture: its place, its sound, then the same three
                            InspectorPage.Line => "LineSection,BlendSection",
                            InspectorPage.Track => "TrackSection",
                            InspectorPage.Transition => "TransitionSection",
                            InspectorPage.Mixed => "MixedSection",
                            InspectorPage.Crop => "CropSection",
                            InspectorPage.Effect => "EffectSection", // an effect has no box: never a place and size
                            _ => "?",
                        };
                        Assert.Equal(expected, Names(InspectorSections.For(page, transform, tab, zoomed)), $"{page}, {tab}, transform {transform}, zoomed {zoomed}");
                    }
    }

    /// <summary>
    /// Advanced with nothing chosen on a clip: the Add page, never the whole clip (owner, 2026-11-16). Pressing the video: the
    /// Video page with its tabs, the tab kept for the session; a split clip's header links to all its parts.
    /// </summary>
    [Test]
    public static void Nothing_chosen_in_advanced_is_the_add_page_and_the_video_has_tabs()
    {
        Text.Language = "en";
        var vm = Video();
        Assert.True(vm.Page == InspectorPage.Facts && vm.IsFactsPage && !vm.IsClipPage, "Advanced, nothing chosen: the edit's facts");
        Assert.True(vm.PageTitle == "a" && vm.PageNote == "Click the video or a layer to change it" && vm.PageGlyph == "film-strip", "its header: the clip's name");
        Assert.True(Names(vm.PageSections) == "FactsSection" && vm.PageTabs.Count == 0, "its facts, no tabs");
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.EditorLayout = EditorLook.Simple;
        Assert.True(vm.Page == InspectorPage.Clip && vm.IsClipPage && !vm.IsFactsPage, "Simple: the whole clip, as before (its tiles act on it)");
        foreach (string name in new[] { nameof(vm.Page), nameof(vm.IsFactsPage), nameof(vm.IsClipPage), nameof(vm.PageTitle), nameof(vm.PageTabs),
                     nameof(vm.PageSections), nameof(vm.Tab), nameof(vm.ShowsAllParts) })
            Assert.True(raised.Contains(name), "the switch refreshes " + name);
        vm.EditorLayout = EditorLook.Advanced;

        var picture = Picture();
        Assert.True(picture.Page == InspectorPage.Clip && picture.PageTitle == "Picture", "a picture has no video bar to press: its own page");
        Assert.Equal("ClipLookSection,ClipColourSection", Names(picture.PageSections), "its filters and colours");
        var label = Caption() with { Group = null, Start = 0, End = 0 };
        picture.Apply(picture.Project.With(label));
        picture.Select(label);
        Assert.Equal("Words,Place", Names(picture.PageTabs.Cast<object>()), "a picture's text has no time to move in: no Motion tab");

        vm.SelectPart(0);
        Assert.True(vm.Page == InspectorPage.Part && vm.PageTitle == "Video" && !vm.ShowsAllParts, "a one-part clip pressed: Video");
        Assert.Equal("Speed,Colour,Sound,Zoom", Names(vm.PageTabs.Cast<object>()), "its tabs");
        Assert.True(vm.Tab == InspectorTab.Speed && Names(vm.PageSections) == "PartHoldSection,PartSpeedSection", "the first tab: Speed");
        Assert.Equal("COLOURS", vm.ColoursHeading, "one part: the colours as before");

        var split = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).SplitAt(10), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        Assert.Equal("COLOURS · ALL PARTS", split.ColoursHeading, "brightness, contrast and saturation are the whole video's");
        split.SelectRow(TimelineRow.Video);
        Assert.True(split.PageTitle == "All parts" && !split.ShowsAllParts, "every part chosen: All parts, no link");
        split.SelectPart(0);
        Assert.True(split.PageTitle == "Part 1" && split.ShowsAllParts, "one of two: its name, and the link to all");
        split.AllPartsCommand.Execute(null);
        Assert.Equal(2, split.SelectedParts.Count, "the link chooses every part");
        split.SelectPart(0);
        split.Tab = InspectorTab.Colour;
        Assert.Equal("PartLookSection,ClipColourSection", Names(split.PageSections), "the Colour tab");
        split.SelectPart(1);
        Assert.Equal(InspectorTab.Colour, split.Tab, "another part pressed keeps the Colour tab");
        split.Tab = InspectorTab.Words;
        Assert.Equal(InspectorTab.Colour, split.Tab, "a tab the page has not is ignored");
        split.Tab = InspectorTab.Zoom;
        Assert.True(split.KeyCommand("NextTab") && split.Tab == InspectorTab.Speed, "Ctrl+Tab wraps from Zoom to Speed");
        Assert.True(split.KeyCommand("PrevTab") && split.Tab == InspectorTab.Zoom, "Ctrl+Shift+Tab goes back");
        split.ClearChoice();
        Assert.True(!split.KeyCommand("NextTab"), "the Add page has no tabs: the key is not used");

        // The Zoom tab with a part chosen and no zoom: nothing tells to choose a part (its section's button starts the tool, which
        // keeps the part and says how to draw the zoom); the zoom hint is the Zoom tab's alone, never under Speed.
        split.SelectPart(0);
        split.Tab = InspectorTab.Zoom;
        Assert.True(Names(split.PageSections) == "ZoomHintSection,ClipPictureSection" && split.ZoomHint == "", "a part chosen: no line telling to choose one");
        split.ZoomCommand.Execute(null);
        Assert.True(split.IsZoomMode && split.SelectedParts.SequenceEqual([0]) && split.ZoomHint == "Draw the area to zoom to, or drag its box to move it",
            "the button's command: the zoom tool on the chosen part, how to draw its zoom");
        Assert.Equal("", split.PageHint, "the Speed tab's hint line: nothing of the zoom tool");
        split.KeyCommand("V");
        split.Tab = InspectorTab.Speed;
        split.ClearChoice();
        Assert.Equal("Choose a part to zoom it", split.ZoomHint, "no part chosen (Simple's Zoom sheet): how to start");

        // The zoom tool opens the Video page on its Zoom tab, saying how to draw the zoom on the part it chose.
        Assert.True(split.KeyCommand("Z") && split.Page == InspectorPage.Part && split.Tab == InspectorTab.Zoom, "Z: the Video page's Zoom tab");
        Assert.True(Names(split.PageSections) == "ZoomHintSection,ClipPictureSection" && split.ZoomHint == "Draw the area to zoom to, or drag its box to move it",
            "a part is chosen: how to draw its zoom, not to choose one");
        split.KeyCommand("V");
        split.SelectPart(1);
        Assert.Equal(InspectorTab.Zoom, split.Tab, "the tool done: the Video page keeps its Zoom tab");
        var ctrl = System.Windows.Input.ModifierKeys.Control;
        Assert.Equal("NextTab", EditorView.KeyName(ctrl, System.Windows.Input.Key.Tab, slider: false), "Ctrl+Tab");
        Assert.Equal("PrevTab", EditorView.KeyName(ctrl | System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.Tab, slider: false), "Ctrl+Shift+Tab");
    }

    /// <summary>A new text opens on its words, not on the Text tab last used for another; pressing a text made before keeps it.</summary>
    [Test]
    public static void A_new_text_opens_on_its_words()
    {
        Text.Language = "en";
        var vm = Video();
        vm.AddTextCommand.Execute(null);
        vm.Words = "GG";
        var first = vm.SelectedItems.Single();
        vm.Tab = InspectorTab.Place;
        vm.Select(first);
        Assert.Equal(InspectorTab.Place, vm.Tab, "a text pressed again: the tab it was on");
        vm.AddTextCommand.Execute(null);
        Assert.True(vm.Tab == InspectorTab.Words && Names(vm.PageSections) == "TextWordsSection", "a new text: its words, font, colour and size");
    }

    /// <summary>A silent clip's Video page has no Sound tab (nothing on it to set), as a picture's text has no Motion.</summary>
    [Test]
    public static void A_silent_clip_has_no_sound_tab()
    {
        var silent = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 0);
        silent.SelectPart(0);
        Assert.Equal("Speed,Colour,Zoom", Names(silent.PageTabs.Cast<object>()), "no Sound tab");
        silent.Tab = InspectorTab.Sound;
        Assert.Equal(InspectorTab.Speed, silent.Tab, "nor can it be chosen");
        Assert.True(silent.KeyCommand("PrevTab") && silent.Tab == InspectorTab.Zoom, "Ctrl+Shift+Tab steps over it");
        var heard = Video();
        heard.SelectPart(0);
        Assert.Equal("Speed,Colour,Sound,Zoom", Names(heard.PageTabs.Cast<object>()), "a clip with sound keeps it");
    }

    [Test]
    public static void The_music_sheet_lists_the_added_sounds_and_a_press_chooses_one()
    {
        Text.Language = "en";
        var sound = new SoundItem(Guid.NewGuid(), 1, 4, @"C:\Music\Song.mp3");
        var text = new TextItem(Guid.NewGuid(), 1, 3, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(text).With(sound), isPicture: false, EditorMode.Library,
            aspect: 16 / 9.0, audioStreams: 3);
        Assert.True(vm.AddedSounds is [{ Items: [var id] }] && id == sound.Id, "the one added sound, not the text");
        vm.ChooseLayerCommand.Execute(vm.AddedSounds[0]);
        Assert.True(vm.Page == InspectorPage.Track && vm.SelectedItems is [SoundItem chosen] && chosen.Id == sound.Id, "a press chooses it: its level shows");
        vm.Apply(vm.Project.Without(sound.Id));
        Assert.Equal(0, vm.AddedSounds.Count, "gone with the sound");
    }

    [Test]
    public static void A_picture_has_its_own_tiles()
    {
        Assert.Equal("Crop,Text,Draw,Shapes,Blur,Colors", Names(SimpleSheet.Tiles(picture: true).Cast<object>()), "a picture");
        Assert.Equal("Trim,Speed,Text,Captions,Zoom,Frame,Colors,Blur,Sound,Transitions", Names(SimpleSheet.Tiles(picture: false).Cast<object>()), "a clip");
        Assert.True(SimpleSheet.ModeOf(SimpleTool.Draw) == EditMode.Draw && SimpleSheet.ModeOf(SimpleTool.Crop) == EditMode.Crop
            && SimpleSheet.ModeOf(SimpleTool.Speed) == EditMode.None, "each tile's mode");
    }

    /// <summary>
    /// Simple after the Advanced studio is the Simple before it (spec 5.9: no new tile, no new sheet): its tiles in their
    /// order, and for every tile on every page the sections its sheet had. A page only Advanced has (the edit's facts, an
    /// effect, a video over the picture) gets what any page a tile does not tell apart gets, no section made for Advanced is
    /// in any sheet, and a thing only Advanced makes, chosen in Simple, opens no sheet of its own.
    /// </summary>
    [Test]
    public static void Simple_has_the_tiles_and_sheets_it_had()
    {
        Assert.Equal("Trim,Speed,Text,Captions,Zoom,Frame,Colors,Blur,Sound,Transitions", Names(SimpleSheet.Tiles(picture: false).Cast<object>()), "a clip's tiles");
        Assert.Equal("Crop,Text,Draw,Shapes,Blur,Colors", Names(SimpleSheet.Tiles(picture: true).Cast<object>()), "a picture's tiles");
        Assert.Equal("Trim,Speed,Text,Captions,Zoom,Frame,Colors,Blur,Sound,Transitions,Crop,Draw,Shapes,Item", string.Join(",", Enum.GetNames<SimpleTool>()), "no tile of a new kind");

        // Each tile's sheet as it was: the pages it tells apart, then (*) every other page.
        var had = new Dictionary<SimpleTool, string>
        {
            [SimpleTool.Trim] = "*=",
            [SimpleTool.Speed] = "Part=PartHoldSection,PartSpeedSection;*=ClipSpeedSection",
            [SimpleTool.Text] = "Text=TextWordsSection,TextMotionSection,TextPlaceSection;*=",
            [SimpleTool.Captions] = "Text=TextWordsSection,TextMotionSection,TextPlaceSection;*=",
            [SimpleTool.Zoom] = "Part=ZoomLevelsSection,PartZoomSection;*=ZoomLevelsSection,ZoomHintSection",
            [SimpleTool.Frame] = "*=FrameSection",
            [SimpleTool.Colors] = "Part=PartLookSection;*=ClipLookSection,ClipColourSection",
            [SimpleTool.Blur] = "Blur=BlurSection;*=",
            [SimpleTool.Sound] = "Track=TrackSection;Part=PartSoundSection,AddedSoundsSection;*=ClipSoundSection,AddedSoundsSection",
            [SimpleTool.Transitions] = "*=TransitionSection",
            [SimpleTool.Crop] = "*=CropSection",
            [SimpleTool.Draw] = "*=LineSection",
            [SimpleTool.Shapes] = "*=ShapeSection",
            [SimpleTool.Item] = "Line=LineSection;Shape=ShapeSection;Image=ImageSection;Mixed=MixedSection;*=",
        };
        foreach (var tool in Enum.GetValues<SimpleTool>())
        {
            var pages = had[tool].Split(';').Select(line => line.Split('=')).ToDictionary(pair => pair[0], pair => pair[1]);
            foreach (var page in Enum.GetValues<InspectorPage>())
                Assert.Equal(pages.GetValueOrDefault(page.ToString(), pages["*"]), Names(SimpleSheet.Sections(tool, page)), $"{tool} on {page}");
        }
        string all = string.Join(",", Enum.GetValues<SimpleTool>().SelectMany(tool => Enum.GetValues<InspectorPage>().SelectMany(page => SimpleSheet.Sections(tool, page))).Distinct().Order());
        Assert.Equal("AddedSoundsSection,BlurSection,ClipColourSection,ClipLookSection,ClipSoundSection,ClipSpeedSection,CropSection,FrameSection,ImageSection,LineSection,"
            + "MixedSection,PartHoldSection,PartLookSection,PartSoundSection,PartSpeedSection,PartZoomSection,ShapeSection,TextMotionSection,TextPlaceSection,TextWordsSection,"
            + "TrackSection,TransitionSection,ZoomHintSection,ZoomLevelsSection", all, "every section a sheet can show: none of Advanced's own");

        // In the model: what only Advanced makes is a chip in Simple, and choosing it opens nothing new.
        var box = new System.Windows.Rect(0.1, 0.1, 0.3, 0.2);
        var effect = new EffectItem(Guid.NewGuid(), 1, 4, EffectKind.Glitch);
        var over = new VideoItem(Guid.NewGuid(), 5, 8, @"C:\Clips\over.mp4", 0, box);
        var masked = new ImageItem(Guid.NewGuid(), 9, 12, @"C:\Clips\logo.png", box) { Mask = MaskKind.Circle, Blend = Blend.Screen, Key = new ColourKey("#00FF00") };
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).With(effect).With(over).With(masked), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3)
        {
            EditorLayout = EditorLook.Simple,
        };
        foreach (var item in new EditItem[] { effect, over })
        {
            vm.Select(item);
            Assert.True(vm.SimpleTool == null && vm.SheetSections.Count == 0, $"{item.GetType().Name} chosen in Simple: no sheet ({vm.SimpleTool}, {Names(vm.SheetSections)})");
        }
        vm.Select(masked);
        Assert.True(vm.SimpleTool == SimpleTool.Item && Names(vm.SheetSections) == "ImageSection", $"a masked, blended, keyed picture: the picture's own small sheet ({Names(vm.SheetSections)})");
    }

    [Test]
    public static void Tool_keys_act_only_where_their_tool_shows()
    {
        var none = System.Windows.Input.ModifierKeys.None;
        Assert.Equal("V,T,U,P,B,C,Z", string.Join(",", new[] { System.Windows.Input.Key.V, System.Windows.Input.Key.T, System.Windows.Input.Key.U,
            System.Windows.Input.Key.P, System.Windows.Input.Key.B, System.Windows.Input.Key.C, System.Windows.Input.Key.Z }
            .Select(k => EditorView.KeyName(none, k, slider: false))), "the tool keys reach the model");
        Assert.Equal("Ctrl+C", EditorView.KeyName(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.C, slider: false), "Ctrl+C still copies");

        var vm = Video();
        Assert.True(vm.KeyCommand("P") && vm.EditMode == EditMode.Draw, "Advanced: P draws");
        Assert.True(vm.KeyCommand("V") && vm.EditMode == EditMode.None, "V: back to choosing");
        Assert.True(!vm.KeyCommand("C") && vm.EditMode == EditMode.None, "a clip has no crop");
        Assert.True(vm.KeyCommand("Z") && vm.EditMode == EditMode.Zoom, "Z: zoom");
        vm.KeyCommand("V");

        vm.EditorLayout = EditorLook.Simple;
        Assert.True(!vm.KeyCommand("P") && vm.EditMode == EditMode.None, "Simple: a clip has no Draw tile");
        Assert.True(!vm.KeyCommand("U") && vm.SimpleTool == null && vm.SelectedParts.Count == 1, "nor Shapes (the part Z chose is still chosen, with no sheet: a part has none)");
        Assert.True(vm.KeyCommand("B") && vm.SimpleTool == SimpleTool.Blur && vm.EditMode == EditMode.Blur, "B opens the Blur tile");
        Assert.True(vm.KeyCommand("V") && vm.SimpleTool == null && vm.EditMode == EditMode.None, "V closes the sheet");
        vm.EditorLayout = EditorLook.Advanced;
        vm.KeyCommand("B");
        vm.EditorLayout = EditorLook.Simple;
        Assert.True(vm.EditMode == EditMode.Blur && vm.SimpleTool == SimpleTool.Blur, "Blur carried over from Advanced opens its sheet");
        Assert.True(vm.KeyCommand("V") && vm.EditMode == EditMode.None && vm.SimpleTool == null, "V closes it and ends the mode");

        var picture = Picture();
        picture.EditorLayout = EditorLook.Simple;
        Assert.True(picture.KeyCommand("C") && picture.SimpleTool == SimpleTool.Crop && picture.EditMode == EditMode.Crop, "a picture's Crop tile");
        Assert.True(!picture.KeyCommand("Z"), "a picture has no zoom");
    }

    [Test]
    public static void A_held_tool_key_acts_once()
    {
        var vm = Video();
        Assert.True(vm.KeyCommand("T") && vm.KeyCommand("T", repeat: true) && vm.KeyCommand("T", repeat: true), "held T is taken");
        Assert.Equal(1, vm.Project.Items.Count, "holding T adds one text");
        vm.EditorLayout = EditorLook.Simple;
        vm.KeyCommand("B");
        vm.KeyCommand("B", repeat: true);
        Assert.True(vm.SimpleTool == SimpleTool.Blur && vm.EditMode == EditMode.Blur, "holding B opens Blur once, it does not flicker shut");
        Assert.True(!vm.KeyCommand("P", repeat: true), "a held key with no tile is still not one of Simple's");
    }

    [Test]
    public static void The_look_is_remembered_and_a_damaged_file_means_simple()
    {
        string file = Path.Combine(Path.GetTempPath(), $"kairos-look-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Equal(EditorLook.Simple, EditorLookMemory.Load(file), "no file: Simple, the first open");
            EditorLookMemory.Save(EditorLook.Advanced, file);
            Assert.Equal("""{"Look":"Advanced"}""", File.ReadAllText(file), "the file");
            Assert.Equal(EditorLook.Advanced, EditorLookMemory.Load(file), "remembered");
            File.WriteAllText(file, "{ not json");
            Assert.Equal(EditorLook.Simple, EditorLookMemory.Load(file), "damaged: Simple");
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>The top bar's line under the title: what the clip is and the edit's length, or a picture's size; what is not known is left out.</summary>
    [Test]
    public static void The_title_note_says_what_the_clip_is()
    {
        Text.Language = "en";
        var clip = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 24), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3,
            sourceWidth: 2560, sourceFps: 59.94);
        Assert.Equal("1440p · 60 fps · 0:24", clip.TitleNote, "height, rate, length");
        var raised = new List<string?>();
        clip.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        clip.Apply(clip.Project.SplitAt(12).WithParts([1], k => k with { Speed = 2 }));
        Assert.Equal("1440p · 60 fps · 0:18", clip.TitleNote, "the edit's length, as the transport shows it (12 s + 12 s at 2×)");
        Assert.True(raised.Contains(nameof(EditorViewModel.TitleNote)), "and it says so when the edit changes");
        Assert.Equal("0:30", Video().TitleNote, "a clip whose size and rate are not known: its length");
        var picture = new EditorViewModel(EditProject.For(@"C:\Clips\b.png", 0), isPicture: true, EditorMode.Library, aspect: 2560 / 1440.0, audioStreams: 0, pictureWidth: 2560);
        Assert.Equal("2560 × 1440", picture.TitleNote, "a picture: its size");
        Assert.Equal("", Picture().TitleNote, "a picture of unknown size: nothing");
    }

    /// <summary>
    /// Where pieces of a note are drawn on a right-to-left line, as the Arabic header draws it (WPF's own text layout): each
    /// piece's centre, smaller to the left. An Arabic probe fixes which way the line's x runs: its first letter is drawn rightmost.
    /// </summary>
    internal static double[] DrawnRightToLeft(string note, params string[] pieces)
    {
        // The app's text blocks keep WPF's default language (en-US) in Arabic too: its digits are European numbers to the layout.
        static System.Windows.Media.FormattedText Line(string s) => new(s, System.Globalization.CultureInfo.GetCultureInfo("en-US"),
            System.Windows.FlowDirection.RightToLeft, new System.Windows.Media.Typeface("Segoe UI"), 12, System.Windows.Media.Brushes.White, 1.0);
        static double Centre(System.Windows.Media.FormattedText line, int start, int length)
        {
            var box = line.BuildHighlightGeometry(new System.Windows.Point(0, 0), start, length).Bounds;
            return box.Left + box.Width / 2;
        }
        var probe = Line("اب");
        double toTheRight = Centre(probe, 0, 1) > Centre(probe, 1, 1) ? 1 : -1;
        var drawn = Line(note);
        return [.. pieces.Select(p => toTheRight * Centre(drawn, note.IndexOf(p, StringComparison.Ordinal), p.Length))];
    }

    /// <summary>
    /// The properties header of one item (spec §6.2, the mockup's "ACE!" / "Text · 0:02.5 – 0:06.0"): its layer's name as the
    /// timeline shows it, then its kind and where its bar is on the edit, cuts and speed counted. In Arabic the kind stays at
    /// the reading start and the range is drawn left to right, as the time axis runs.
    /// </summary>
    [Test]
    public static void The_header_names_one_item_by_its_layer_with_its_kind_and_time() => TestKit.OnSta(() =>
    {
        Text.Language = "en";
        static string Held(string times) => (char)0x200E + times + (char)0x200E;
        var vm = Video();
        var text = new TextItem(Guid.NewGuid(), 2, 20, "GG WP", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var arrow = new ShapeItem(Guid.NewGuid(), 4, 6, ShapeKind.Arrow, new System.Windows.Point(0.5, 0.5), new System.Windows.Point(0.6, 0.6), "#FFFFFF", 0.01);
        vm.Apply(vm.Project.With(text).With(arrow));
        vm.Select(text);
        Assert.Equal("GG WP", vm.PageTitle, "a text: its words, as its layer is named");
        Assert.Equal("Text · " + Held("0:02.0 – 0:20.0"), vm.PageNote, "its kind and time");
        vm.Apply(vm.Project.SplitAt(10).WithParts([1], k => k with { Speed = 2 }));
        Assert.Equal("Text · " + Held("0:02.0 – 0:15.0"), vm.PageNote, "the time on the edit: 10 s, then 10 s at 2×");
        vm.Select(arrow);
        Assert.Equal("Arrow", vm.PageTitle, "a shape: its kind's name");
        Assert.Equal("Shape · " + Held("0:04.0 – 0:06.0"), vm.PageNote, "a shape's kind and time");
        vm.Select(text, add: true);
        Assert.Equal("2 selected", vm.PageNote, "several: how many, as before");

        var picture = Picture();
        var label = text with { Id = Guid.NewGuid(), Start = 0, End = 0 };
        picture.Apply(picture.Project.With(label));
        picture.Select(label);
        Assert.Equal("GG WP", picture.PageTitle, "on a picture: the name too");
        Assert.Equal("Text", picture.PageNote, "and its kind alone: a picture has no time");

        Text.Language = "ar";
        try
        {
            vm.Select(text);
            var at = DrawnRightToLeft(vm.PageNote, "0:02.0", "0:15.0", Text.Get("editor.page.text"));
            Assert.True(at[0] < at[1], "drawn in Arabic: the range reads left to right (" + vm.PageNote + ")");
            Assert.True(at[1] < at[2], "and the kind stays at the reading start, on the right");
        }
        finally
        {
            Text.Language = "en";
        }
    });

    /// <summary>The header's tile takes the colour of what the mode makes while nothing is chosen, as its layer will have.</summary>
    [Test]
    public static void The_header_tile_takes_the_modes_kind_colour()
    {
        var accent = System.Windows.Media.Color.FromRgb(0xF4, 0x8B, 0xA4);
        Assert.Equal(EditTimeline.LineColour, EditorView.PageColour(InspectorPage.Line, null, accent), "Draw: a line's amber");
        Assert.Equal(EditTimeline.VioletColour, EditorView.PageColour(InspectorPage.Shape, null, accent), "Shapes: a shape's violet");
        Assert.Equal(EditTimeline.BlurColour, EditorView.PageColour(InspectorPage.Blur, null, accent), "Blur: its grey");
        Assert.Equal(EditTimeline.VideoColour, EditorView.PageColour(InspectorPage.Clip, null, accent), "a picture's page: the video's blue");
        Assert.Equal(accent, EditorView.PageColour(InspectorPage.Facts, null, accent), "the facts page, about nothing chosen: the accent");
        var text = new TextItem(Guid.NewGuid(), 2, 20, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        Assert.Equal(EditTimeline.KindColour(text), EditorView.PageColour(InspectorPage.Text, text, accent), "one chosen: its own kind");
    }

    /// <summary>The panel's tabs: each its icon and word (spec A.4, A.5); the words while the panel has 300 DIPs, else the icons alone (A.7).</summary>
    [Test]
    public static void Each_tab_has_its_icon_and_word_and_its_words_need_300() => LanguageTests.WithLanguage("en", () =>
    {
        foreach (var (tab, icon, word) in new[]
        {
            (InspectorTab.Speed, "gauge", "Speed"), (InspectorTab.Colour, "palette", "Colour"), (InspectorTab.Sound, "speaker-high", "Sound"),
            (InspectorTab.Zoom, "magnifying-glass-plus", "Zoom"), (InspectorTab.Words, "text-t", "Text"), (InspectorTab.Motion, "sparkle", "Motion"),
            (InspectorTab.Place, "arrows-out-cardinal", "Place"),
        })
        {
            Assert.Equal(icon, EditorView.TabIcon(tab), tab + "'s icon");
            Assert.Equal(word, Text.Get(EditorView.TabWord(tab)), tab + "'s word");
        }
        Assert.True(EditorLayout.TabWords(300) && !EditorLayout.TabWords(299.5), "words from 300 DIPs");
        Assert.True(EditorLayout.TabWords(EditorLayout.Sizes(EditorLook.Advanced, SizeLevel.Compact).Properties), "Compact's panel and wider: icon and word");
        Assert.True(!EditorLayout.TabWords(EditorLayout.Sizes(EditorLook.Advanced, SizeLevel.Small).Properties), "Small's card, 280 beside the library's rail: the icons alone");
        Assert.True(!EditorLayout.TabWords(Dividers.MinPanel), "a panel dragged down to its least: the icons alone");
    });

    /// <summary>
    /// Simple's play bar over the picture (owner 2026-11-20) comes with the mouse on the picture and never covers what is worked on
    /// there: not while something on it is chosen, nor while a tool draws on it; Tab's focus always shows it; Advanced and a picture
    /// have none.
    /// </summary>
    [Test]
    public static void The_play_bar_over_the_picture_keeps_off_what_is_worked_on()
    {
        Assert.True(EditorView.PlayBarShows(simple: true, timeline: true, keys: false, mouseOnPicture: true, chosen: 0, EditMode.None), "the mouse on the picture, nothing chosen: shown");
        Assert.True(!EditorView.PlayBarShows(true, true, false, mouseOnPicture: false, 0, EditMode.None), "the mouse elsewhere: gone");
        Assert.True(!EditorView.PlayBarShows(true, true, false, true, chosen: 1, EditMode.None), "something chosen on the picture: gone");
        foreach (var mode in Enum.GetValues<EditMode>())
            Assert.Equal(mode is EditMode.None or EditMode.Transitions, EditorView.PlayBarShows(true, true, false, true, 0, mode), mode + ": only a mode that draws nothing on the picture keeps it");
        Assert.True(EditorView.PlayBarShows(true, true, keys: true, mouseOnPicture: false, chosen: 2, EditMode.Draw), "Tab in the bar: shown, whatever else");
        Assert.True(!EditorView.PlayBarShows(simple: false, true, true, true, 0, EditMode.None), "Advanced: its play bar stays in its strip");
        Assert.True(!EditorView.PlayBarShows(true, timeline: false, true, true, 0, EditMode.None), "a picture: no play bar");
    }

    /// <summary>
    /// Advanced with nothing chosen shows the whole edit's facts and no controls (spec 5.1): it never repeats the library, and
    /// the edit's length follows the edit.
    /// </summary>
    [Test]
    public static void Nothing_chosen_shows_the_edits_facts_and_no_controls() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        SectionStackTests.Theme();
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3, sourceWidth: 2560, sourceFps: 60);
        Assert.Equal("Resolution=2560 × 1440,Frame rate=60 fps,Length=0:30,Parts=1", string.Join(",", vm.Facts.Select(f => f.Label + "=" + f.Value)), "its facts");
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.PlayheadOutput = 10;
        vm.KeyCommand("S");
        Assert.True(vm.IsFactsPage && vm.Facts[^1].Value == "2" && raised.Contains(nameof(vm.Facts)), "a split: still nothing chosen, two parts now");
        Assert.Equal("Length=0:30,Parts=1", string.Join(",", Video().Facts.Select(f => f.Label + "=" + f.Value)), "what is not known is left out");

        var made = SectionStackTests.Made(vm, "FactsSection");
        var words = SectionStackTests.Under<System.Windows.Controls.TextBlock>(made).Select(t => t.Text).ToList();
        Assert.True(words.Contains("Resolution") && words.Contains("2560 × 1440") && words.Contains("Parts"), "the facts show: " + string.Join(" | ", words));
        Assert.True(!SectionStackTests.Under<System.Windows.Controls.Primitives.ButtonBase>(made).Any() && !SectionStackTests.Under<System.Windows.Controls.Primitives.RangeBase>(made).Any()
            && !SectionStackTests.Under<System.Windows.Controls.TextBox>(made).Any(), "and no controls: nothing to press, slide or type");
    }));

    /// <summary>
    /// The library has a tab for each kind of thing (a screenshot: only what a still picture can take), each with its icon, its
    /// name and its hint in all nine languages, and a pane of its own.
    /// </summary>
    [Test]
    public static void Every_library_tab_has_a_pane_and_a_name_in_nine_languages() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        Assert.Equal("Media,Sound,Text,Captions,Stickers,Effects,Transitions,Colour,Draw", Names(LibraryTabs.For(picture: false).Cast<object>()), "a clip's tabs, in order");
        Assert.Equal("Text,Stickers,Colour,Draw", Names(LibraryTabs.For(picture: true).Cast<object>()), "a screenshot has no time, no sound, nothing said");
        foreach (string language in new[] { "en", "ar", "de", "es", "fr", "pt-BR", "ru", "zh-Hans", "it" })
        {
            var words = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(System.IO.File.ReadAllText(EditorLayoutTests.SourceFile("App", "Lang", language + ".json")))!;
            foreach (var tab in Enum.GetValues<LibraryTab>())
                Assert.True(words.GetValueOrDefault(LibraryTabs.WordKey(tab)) is { Length: > 0 } && words.GetValueOrDefault(LibraryTabs.HintKey(tab)) is { Length: > 0 },
                    $"{language}: {tab} has its name ({LibraryTabs.WordKey(tab)}) and its hint ({LibraryTabs.HintKey(tab)})");
        }
        Assert.Equal(9, Enum.GetValues<LibraryTab>().Select(LibraryTabs.Icon).Distinct().Count(), "an icon of its own each");

        LanguageTests.WithLanguage("en", () =>
        {
            var vm = Video();
            var library = new EditorLibrary(vm, new System.Windows.Controls.Border());
            foreach (var tab in LibraryTabs.For(picture: false))
                library.SetPane(tab, LibraryPanes.For(vm, tab));
            Assert.Equal("Media,Sound,Text,Captions,Stickers,Effects,Transitions,Colours,Draw",
                Names(library.Tabs.Select(t => (object)System.Windows.Automation.AutomationProperties.GetName(t))), "the rail's tabs by name");
            Assert.True(LibraryTabs.For(picture: false).All(tab => library.Pane(tab) is LibraryPane), "a pane each");
            Assert.True(library.Tabs[0].IsChecked == true || library.Tabs.Count(t => t.IsChecked == true) == 1, "one tab open");
            vm.LibraryTab = LibraryTab.Draw;
            Assert.True(library.Tabs[^1].IsChecked == true && Video().LibraryTab == LibraryTab.Draw, "the open tab is kept for the sitting: the next clip opens on it");
            Assert.Equal(LibraryTab.Text, Picture().LibraryTab == LibraryTab.Draw ? LibraryTab.Text : Picture().LibraryTab, "a screenshot keeps to its own tabs");

            // Where the pane has no room beside the rail it opens over the picture, and a tile's press shuts it.
            var flyout = new System.Windows.Controls.Border();
            var small = new EditorLibrary(vm, flyout);
            small.SetPane(LibraryTab.Draw, LibraryPanes.For(vm, LibraryTab.Draw));
            small.Lay(56, words: false, paneBeside: false);
            Assert.True(small.Flies && !small.FlyoutOpen && flyout.Visibility == System.Windows.Visibility.Collapsed && small.Tabs.All(t => t.Content == null && t.IsChecked != true),
                "the narrow rail: icons alone, no pane until a tab is pressed");
            small.Tabs[^1].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.True(small.FlyoutOpen && flyout.Child == small.Pane(LibraryTab.Draw) && flyout.Visibility == System.Windows.Visibility.Visible, "pressed: its pane over the picture");
            small.CloseFlyout();
            Assert.True(!small.FlyoutOpen && flyout.Visibility == System.Windows.Visibility.Collapsed, "a press elsewhere shuts it");
            Assert.Equal((54.0, true), EditorLibrary.TabFit(600, 9, words: true), "a tall rail: its tabs at their own height with their words");
            Assert.Equal((36.0, false), EditorLibrary.TabFit(358, 9, words: true), "a short one: the words give way so every tab still shows");
            Assert.Equal((28.0, false), EditorLibrary.TabFit(286, 9, words: false), "the shortest window: the icons close up, all nine in sight");
            Assert.True(9 * (28 + 2) + 16 <= 286, "and they fit it");
            small.Lay(76, words: true, paneBeside: true);
            Assert.True(!small.Flies && flyout.Child == null && small.Tabs.All(t => t.Content != null), "room again: the pane beside the rail, the tabs with their words");
            vm.LibraryTab = LibraryTab.Media;
        });
    });

    /// <summary>
    /// The Select tool shows it is on whenever no mode runs, also after it is pressed while already on (a toggle would untick
    /// itself there, and choosing no mode again changes nothing, so nothing would tick it back).
    /// </summary>
    [Test]
    public static void The_select_tool_stays_on_when_pressed_while_on() => TestKit.OnSta(() =>
    {
        var xaml = System.Xml.Linq.XElement.Load(EditorLayoutTests.SourceFile("Ui", "Edit", "EditorView.xaml"));
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var element = xaml.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "SelectTool");
        // The control the page really makes, bound and commanded as the page binds it.
        var tool = (System.Windows.Controls.Primitives.ToggleButton)Activator.CreateInstance(
            typeof(System.Windows.Controls.Button).Assembly.GetType("System.Windows.Controls." + element.Name.LocalName, throwOnError: false)
            ?? typeof(System.Windows.Controls.Button).Assembly.GetType("System.Windows.Controls.Primitives." + element.Name.LocalName, throwOnError: true)!)!;
        var vm = Video();
        // Its tick and its command as the page writes them (read, not copied: a change there is tested here).
        string isChecked = (string)element.Attribute("IsChecked")!, command = (string)element.Attribute("Command")!;
        var tick = System.Text.RegularExpressions.Regex.Match(isChecked, @"^\{Binding (\w+), Mode=(\w+), Converter=\{StaticResource Eq\}, ConverterParameter=(\w+)\}$");
        var commanded = System.Text.RegularExpressions.Regex.Match(command, @"^\{Binding (\w+)\}$");
        Assert.True(tick.Success && commanded.Success, $"the page binds Select as {isChecked} {command}");
        System.Windows.Data.BindingOperations.SetBinding(tool, System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new System.Windows.Data.Binding(tick.Groups[1].Value)
            {
                Source = vm, Mode = Enum.Parse<System.Windows.Data.BindingMode>(tick.Groups[2].Value), Converter = new Kairos.Ui.EqualsConverter(),
                ConverterParameter = tick.Groups[3].Value,
            });
        tool.Command = (System.Windows.Input.ICommand)typeof(EditorViewModel).GetProperty(commanded.Groups[1].Value)!.GetValue(vm)!;
        void Press() => typeof(System.Windows.Controls.Primitives.ButtonBase)
            .GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(tool, null);
        Assert.True(tool.IsChecked == true, "no mode: Select is on");
        Press();
        Assert.True(tool.IsChecked == true && vm.EditMode == EditMode.None, "pressed while on: still on");
        vm.DrawCommand.Execute(null);
        Assert.True(tool.IsChecked == false, "Draw starts: Select is off");
        Press();
        Assert.True(tool.IsChecked == true && vm.EditMode == EditMode.None, "pressed: the mode ends and Select is on");
    });

    [Test]
    public static void A_cut_keeps_what_was_chosen()
    {
        // A tester's report (2026-11-16): a cut used to choose the part after it, so the sound set next went to that part only.
        var vm = Video();
        string Chosen() => string.Join(",", vm.SelectedParts.Order());
        vm.PlayheadOutput = 10;
        vm.SplitCommand.Execute(null);
        Assert.True(vm.Project.Kept.Count == 2 && Chosen() == "", "nothing chosen stays nothing: no part shows that nobody pressed");

        vm.SelectPart(1); // 10..30
        vm.PlayheadOutput = 20;
        vm.SplitCommand.Execute(null);
        Assert.Equal("1,2", Chosen(), "a chosen part cut: both its halves stay chosen");
        Assert.Equal(InspectorPage.Part, vm.Page, "the panel stays on them");
        vm.UndoCommand.Execute(null);
        Assert.True(vm.Project.Kept.Count == 2 && Chosen() == "", "the cut undone: its numbers would name other parts, so the choice goes");
        vm.RedoCommand.Execute(null);
        vm.SelectPart(1);

        vm.SelectPart(0); // 0..10, then a cut in a part after it
        vm.PlayheadOutput = 25;
        vm.SplitCommand.Execute(null);
        Assert.Equal("0", Chosen(), "a cut elsewhere: the same part stays chosen");
        vm.SelectPart(3); // 25..30, then a cut in a part before it
        vm.PlayheadOutput = 5;
        vm.SplitCommand.Execute(null);
        Assert.Equal("4", Chosen(), "a cut before it: the same part, one on");

        vm.SelectRow(TimelineRow.Video);
        vm.PlayheadOutput = 12;
        vm.SplitCommand.Execute(null);
        Assert.True(vm.Project.Kept.Count == 6 && vm.SelectedParts.Count == 6 && vm.IsRowChosen(TimelineRow.Video), "all of the video chosen: all of it still, after the cut");
        Assert.Equal(Text.Get("editor.page.allParts"), vm.PageTitle, "its title says so");

        vm.UndoCommand.Execute(null);
        Assert.True(vm.Project.Kept.Count == 5 && vm.SelectedParts.Count == 5, "all of the video chosen stays all of it through an undo");

        // A freeze puts a still (and the pieces around it) where one part was: the same parts stay chosen.
        vm.SelectPart(4); // the last part
        vm.PlayheadOutput = 1;
        vm.FreezeCommand.Execute(null);
        Assert.True(vm.Project.Kept.Count == 7 && Chosen() == "6", "a freeze before it: the same last part, two on");

        var one = Video();
        one.SelectPart(0);
        Assert.True(one.IsRowChosen(TimelineRow.Video), "a one-part clip pressed is all of the video: its name in the names column shows it too");
    }

    [Test]
    public static void Simple_shows_where_an_edit_goes()
    {
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).SplitAt(10), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        vm.EditorLayout = EditorLook.Simple;
        Assert.True(vm.ShowsAllParts && !vm.WholeClipShown, "a split clip in Simple: its card offers All parts; no sheet, no tint");
        vm.OpenToolCommand.Execute(SimpleTool.Speed);
        Assert.True(vm.Page == InspectorPage.Clip && vm.WholeClipShown, "Speed with nothing chosen changes the whole clip: every part is tinted");
        Assert.True(!vm.ShowsAllParts, "and All parts goes: the edit already goes to every part");
        vm.SelectPart(0);
        Assert.True(!vm.WholeClipShown && vm.SimpleTool == SimpleTool.Speed, "a part pressed: only it shows chosen, its own speed");
        vm.AllPartsCommand.Execute(null);
        Assert.True(vm.SelectedParts.Count == 2 && !vm.ShowsAllParts, "All parts chooses every part, then goes");
        vm.ClearChoice();
        vm.EditorLayout = EditorLook.Advanced;
        Assert.True(!vm.WholeClipShown && !vm.ShowsAllParts, "Advanced: no tint, and the link only on the Video page");
    }

    /// <summary>
    /// A part pressed is only chosen: no sheet opens for it (owner, 2026-11-20: pressing the clip opened Speed, "not that
    /// page"). A sheet already open that acts on parts follows the part; one that cannot (Frame) closes, as a tile lets go of a
    /// choice it cannot act on.
    /// </summary>
    [Test]
    public static void A_part_pressed_is_only_chosen()
    {
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).SplitAt(10), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        vm.EditorLayout = EditorLook.Simple;
        vm.SelectPart(1);
        Assert.True(vm.SimpleTool == null && vm.SelectedParts.Count == 1, "no sheet: the part is chosen, nothing more");
        foreach (var tool in new[] { SimpleTool.Speed, SimpleTool.Colors, SimpleTool.Sound, SimpleTool.Zoom, SimpleTool.Transitions })
        {
            vm.OpenToolCommand.Execute(tool);
            vm.SelectPart(0);
            Assert.True(vm.SimpleTool == tool && vm.SelectedParts.Count == 1 && vm.SelectedParts[0] == 0, $"{tool} open: it stays open, on the part pressed");
            vm.CloseSheet();
        }
        vm.OpenToolCommand.Execute(SimpleTool.Frame);
        vm.SelectPart(1);
        Assert.True(vm.SimpleTool == null && vm.SelectedParts.Count == 1, "Frame open: it cannot act on a part, so it closes; no other sheet opens");
    }

    /// <summary>
    /// Simple's Cut tile (قص) cuts at the playhead at once (owner, 2026-11-20: "cut means cut, right here"): no sheet opens, an
    /// open one stays, what is chosen stays chosen, and the cut is one step to undo.
    /// </summary>
    [Test]
    public static void The_cut_tile_cuts_at_the_playhead_at_once()
    {
        var vm = Video();
        vm.EditorLayout = EditorLook.Simple;
        vm.PlayheadOutput = 10;
        vm.OpenToolCommand.Execute(SimpleTool.Trim);
        Assert.True(vm.Project.Kept.Count == 2 && vm.SimpleTool == null, "one press: two parts, no sheet");
        vm.OpenToolCommand.Execute(SimpleTool.Speed);
        vm.SelectPart(1);
        vm.PlayheadOutput = 20;
        vm.OpenToolCommand.Execute(SimpleTool.Trim);
        Assert.True(vm.Project.Kept.Count == 3 && vm.SimpleTool == SimpleTool.Speed && vm.SelectedParts.Count == 2,
            "Speed stays open on the same video: the chosen part as both its halves");
        vm.UndoCommand.Execute(null);
        Assert.Equal(2, vm.Project.Kept.Count, "the cut is one step to undo");
    }

    /// <summary>
    /// Simple's card header says the next step (owner, 2026-11-20): nothing chosen, a part then a tool; a part chosen, now a
    /// tool; that tool's sheet open, the first hint again.
    /// </summary>
    [Test]
    public static void The_header_hint_follows_the_step()
    {
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30).SplitAt(10), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        vm.EditorLayout = EditorLook.Simple;
        string Hint() => SimpleSheet.HintKey(vm.SelectedParts.Count > 0, vm.SimpleTool);
        Assert.Equal("editor.simple.tapPart", Hint(), "nothing chosen: a part, then a tool");
        vm.SelectPart(1);
        Assert.Equal("editor.simple.pickTool", Hint(), "a part chosen: now a tool");
        vm.OpenToolCommand.Execute(SimpleTool.Speed);
        Assert.Equal("editor.simple.tapPart", Hint(), "its sheet open: that step is done");
        vm.CloseSheet();
        vm.AllPartsCommand.Execute(null);
        Assert.True(vm.SelectedParts.Count == 2 && Hint() == "editor.simple.pickTool", "every part chosen: a tool now");
    }
}
