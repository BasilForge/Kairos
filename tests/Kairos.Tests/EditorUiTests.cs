using Kairos.App;
using Kairos.Engine;
using Kairos.Engine.Audio;
using Kairos.Engine.Edit;
using Kairos.Ui;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The editor's windows and their view models (no window is shown).</summary>
public static class EditorUiTests
{
    static ClipItem Item(string path, ClipKind kind) => new()
    {
        Path = path,
        Name = Path.GetFileNameWithoutExtension(path),
        App = "Game",
        Time = new DateTime(2026, 10, 16, 12, 0, 0),
        Size = 1024,
        Kind = kind,
    };

    [Test]
    public static void Playing_a_video_opens_kairos_player()
    {
        Text.Language = "en";
        var vm = new ClipsViewModel(() => Path.GetTempPath(), () => "Alt+F10", () => "Alt+F12");
        ClipItem? video = null, picture = null;
        vm.VideoRequested += c => video = c;
        vm.PictureRequested += c => picture = c;
        vm.PlayCommand.Execute(Item(@"C:\Clips\Game\a.mp4", ClipKind.Video));
        vm.PlayCommand.Execute(Item(@"C:\Clips\Game\b.png", ClipKind.Picture));
        Assert.Equal("a", video?.Name, "a video opens in Kairos, not the Windows player");
        Assert.Equal("b", picture?.Name, "a picture in the picture viewer");
    }

    static readonly ClipSpan Plain = new(0, 30);

    static EditorViewModel Picture() =>
        new(EditProject.For(@"C:\Clips\b.png", 0), isPicture: true, EditorMode.Library, aspect: 2, audioStreams: 0);

    [Test]
    public static void Reset_brings_the_clip_back_as_it_was_and_one_undo_returns_the_edits()
    {
        var vm = Video();
        Assert.True(!vm.ResetCommand.CanExecute(null), "nothing to reset");
        var text = new TextItem(Guid.NewGuid(), 1, 3, "GG", new System.Windows.Rect(0.1, 0.1, 0.3, 0.08), "#FFFFFF", 0.06, TextEffect.Box);
        vm.Apply(vm.Project.SplitAt(10).With(text));
        Assert.True(vm.ResetCommand.CanExecute(null), "edits: it can reset");
        vm.ResetCommand.Execute(null);
        Assert.True(vm.AskingReset && !vm.Project.IsUnchanged, "asks first, nothing changed yet");
        vm.CancelResetCommand.Execute(null);
        Assert.True(!vm.AskingReset && vm.Project.Items.Count == 1, "kept");
        vm.ResetCommand.Execute(null);
        vm.ConfirmResetCommand.Execute(null);
        Assert.True(!vm.AskingReset && vm.Project.IsUnchanged, "the clip as it was");
        vm.UndoCommand.Execute(null);
        Assert.True(vm.Project.Kept.Count == 2 && vm.Project.Items.Count == 1, "one undo returns every edit");
    }

    [Test]
    public static void The_whole_clips_speed_sets_every_part_and_says_when_they_differ()
    {
        var vm = Video();
        vm.Apply(vm.Project.SplitAt(10).SplitAt(20));
        Assert.Equal(3, vm.Project.Kept.Count, "three parts");
        vm.ClipSpeed = 2;
        Assert.True(vm.Project.Kept.All(k => Math.Abs(k.Speed - 2) < 1e-9), "every part at 2x");
        Assert.Equal("2.0×", vm.ClipSpeedLabel, "the label");
        vm.SelectPart(0);
        vm.PartSpeed = 1;
        Assert.True(double.IsNaN(vm.ClipSpeed), "the parts differ now");
        Assert.Equal(Text.Get("editor.speed.varies"), vm.ClipSpeedLabel, "and the label says so");
        Assert.True(vm.ClipSpeeds.All(s => !s.IsSelected), "no speed tile chosen");
        vm.ClipSpeeds.Single(s => Math.Abs(s.Value - 0.5) < 1e-9).IsSelected = true;
        Assert.True(vm.Project.Kept.All(k => Math.Abs(k.Speed - 0.5) < 1e-9), "a tile sets them all");
        Assert.True(vm.ClipSpeeds.Single(s => Math.Abs(s.Value - 0.5) < 1e-9).IsSelected, "and shows as chosen");
    }

    /// <summary>From the share panel too, Save asks how to save (a new copy or in place of the original).</summary>
    [Test]
    public static void The_share_editor_saves_like_the_library()
    {
        Text.Language = "en";
        Assert.Equal("Export", Video(EditorMode.Share).PrimaryLabel, "share");
        Assert.Equal("Export", Video().PrimaryLabel, "library");
        var vm = Video(EditorMode.Share);
        bool asked = false;
        vm.SaveAsked += () => asked = true;
        Assert.True(!vm.PrimaryCommand.CanExecute(null), "nothing to save yet");
        vm.PlayheadOutput = 10;
        vm.KeyCommand("S");
        vm.PrimaryCommand.Execute(null);
        Assert.True(asked, "asks how to save");
    }

    /// <summary>
    /// Saving keeps the editor up with its progress until the edit is fully written (nothing can be changed, closed or
    /// pressed meanwhile); then it is done. A cancel or a failure goes back to editing.
    /// </summary>
    [Test]
    public static void Saving_shows_its_progress_and_holds_the_editor()
    {
        Text.Language = "en";
        var vm = Video();
        bool closed = false, cancelled = false;
        vm.Closed += () => closed = true;
        vm.PlayheadOutput = 10;
        vm.KeyCommand("S");
        vm.BeginSaving(replace: false, cancel: () => cancelled = true);
        Assert.True(vm.IsSaving && vm.SavePercent == "0%" && vm.SaveNote == "As a new copy", "saving, from 0%");
        vm.ReportSaving(0.456);
        Assert.Equal("45%", vm.SavePercent, "its progress");
        Assert.True(!vm.KeyCommand("Delete") && !vm.KeyCommand("S") && vm.Project.Kept.Count == 2, "no edits meanwhile");
        vm.CloseCommand.Execute(null);
        Assert.True(!closed && !vm.AskingDiscard, "and no leaving");
        vm.CancelSaveCommand.Execute(null);
        Assert.True(cancelled, "Cancel stops the save");
        vm.EndSaving();
        Assert.True(!vm.IsSaving, "back to editing");
        vm.BeginSaving(replace: true, cancel: () => { });
        Assert.Equal("Replacing the original", vm.SaveNote, "in place of the original");
        vm.FinishSaving();
        Assert.True(vm.IsSaving && vm.SaveDone && vm.SavePercent == "100%", "done: full, a check");
        vm.EndSaving();
        vm.BeginSaving(replace: false, cancel: () => { });
        vm.FailSaving("disk full");
        Assert.True(vm.HasSaveError && vm.SaveError.Contains("disk full", StringComparison.Ordinal), "why it failed");
        vm.BackToEditingCommand.Execute(null);
        Assert.True(!vm.IsSaving, "back to editing");
    }

    /// <summary>Back with changes asks before throwing them away (Esc never leaves: spec §2.2).</summary>
    [Test]
    public static void Leaving_with_changes_asks_first()
    {
        var vm = Video();
        bool closed = false;
        vm.Closed += () => closed = true;
        vm.CloseCommand.Execute(null);
        Assert.True(closed && !vm.AskingDiscard, "nothing changed: it just closes");

        vm = Video();
        closed = false;
        vm.Closed += () => closed = true;
        vm.PlayheadOutput = 10;
        vm.KeyCommand("S");
        vm.CloseCommand.Execute(null);
        Assert.True(!closed && vm.AskingDiscard, "asks first");
        vm.KeepEditingCommand.Execute(null);
        Assert.True(!closed && !vm.AskingDiscard && vm.Project.Kept.Count == 2, "keeps editing, the edit intact");
        vm.CloseCommand.Execute(null);
        vm.DiscardCommand.Execute(null);
        Assert.True(closed && !vm.AskingDiscard, "thrown away only when asked to");
    }

    /// <summary>Stands in for the preview player: no picture decoding, no sound.</summary>
    internal sealed class FakeSession : IPlayerSession
    {
        public readonly List<double> Starts = [];
        public readonly List<int> Widths = [];
        /// <summary>Each started part: its pictures are decoded for a quarter turn.</summary>
        public readonly List<bool> Sideways = [];
        public readonly List<Action<double>> Positions = [];
        public readonly List<Action<byte[], double>?> Filters = [];
        /// <summary>Where each part read ahead starts, and each started or read-ahead part's picture.</summary>
        public readonly List<double> Queued = [];
        public readonly List<System.Windows.Media.Imaging.WriteableBitmap> Pictures = [];
        public bool Playing;
        public Kairos.Engine.Share.TrackMix? Mix;
        public double Rate = 1;
        public readonly List<(Kairos.Engine.Edit.SpeedRamp Ramp, double At)?> Ramps = [];
        Action<string?>? _ended;
        (Action<double> Position, Action<string?> Ended, Action<byte[], double>? Filter, Kairos.Engine.Share.TrackMix? Mix, double Volume)? _next;

        public bool Start(string clip, double from, double to, int width, int height,
            Action<System.Windows.Media.Imaging.WriteableBitmap> show, Action<double> position, Action<string?> ended, double rate = 1,
            Action<byte[], double>? filter = null, Kairos.Engine.Share.TrackMix? mix = null, (Kairos.Engine.Edit.SpeedRamp Ramp, double At)? ramp = null, bool sideways = false)
        {
            Ramps.Add(ramp);
            Starts.Add(from);
            Widths.Add(width);
            Sideways.Add(sideways);
            Mix = mix;
            Rate = rate;
            Positions.Add(ShownFirst(show, position));
            Filters.Add(filter);
            Playing = true;
            _ended = ended;
            _next = null;
            return true;
        }

        public bool Queue(string clip, double from, double to, int width, int height,
            Action<System.Windows.Media.Imaging.WriteableBitmap> show, Action<double> position, Action<string?> ended, double rate,
            Action<byte[], double>? filter, Kairos.Engine.Share.TrackMix? mix, double volume, (Kairos.Engine.Edit.SpeedRamp Ramp, double At)? ramp = null, bool sideways = false)
        {
            Queued.Add(from);
            _next = (ShownFirst(show, position), ended, filter, mix, volume);
            return true;
        }

        /// <summary>A new picture, shown with the first position, as the player does once its first frame is in it.</summary>
        Action<double> ShownFirst(Action<System.Windows.Media.Imaging.WriteableBitmap> show, Action<double> position)
        {
            var picture = new System.Windows.Media.Imaging.WriteableBitmap(2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            Pictures.Add(picture);
            bool shown = false;
            return t =>
            {
                if (!shown)
                {
                    shown = true;
                    show(picture);
                }
                position(t);
            };
        }

        /// <summary>The playing part plays to its end: the part read ahead goes on, as the player does.</summary>
        public void End()
        {
            var ended = _ended!;
            if (_next is { } next)
            {
                Positions.Add(next.Position);
                Filters.Add(next.Filter);
                (Mix, Volume, _ended, _next) = (next.Mix, next.Volume, next.Ended, null);
            }
            else
                Playing = false;
            ended(null);
        }

        public void Stop()
        {
            Playing = false;
            _next = null;
        }

        public double Volume { get; set; }
    }

    /// <summary>
    /// A split clip plays straight through: the next part is read ahead while this one plays and goes on the moment it
    /// ends (it was started only then, its picture blank while the clip was opened and read up to the cut: black between
    /// the parts, 2026-10-22); and a part's picture shows only once its first frame is in it.
    /// </summary>
    [Test]
    public static void A_split_clip_plays_straight_through_without_a_blank_picture() => OnSta(() =>
    {
        var vm = Video();
        vm.Apply(vm.Project.SplitAt(10)); // two parts: 0..10 and 10..30
        var session = new FakeSession();
        var shown = new List<System.Windows.Media.Imaging.BitmapSource?>();
        using var playback = new EditorPlayback(vm, shown.Add, _ => { }, session);
        vm.KeyCommand("Space");
        Assert.True(session.Playing && shown.Count == 0, "playing, its picture not shown blank: the one before stays");
        session.Positions[0](0);
        Assert.True(shown.Count == 1 && shown[0] == session.Pictures[0], "shown with its first frame");

        session.Positions[0](7.9);
        Assert.Equal(0, session.Queued.Count, "more than 2 s left: the next part is not read yet");
        session.Positions[0](8.1);
        Assert.Equal("10", string.Join(",", session.Queued), "2 s before the cut, the next part is read ahead");
        session.Positions[0](9);
        Assert.Equal(1, session.Queued.Count, "read ahead once");

        vm.ClipTracks[0].Level = 0.5;
        Assert.True(session.Queued.Count == 1 && session.Starts.Count == 1, "a sound level changed: both play on, nothing read again");

        session.End();
        Assert.True(session.Playing && session.Starts.Count == 1, "the next part goes on, not started again");
        Assert.Equal(1, shown.Count, "its picture waits for its first frame");
        session.Positions[^1](10);
        Assert.True(shown.Count == 2 && shown[1] == session.Pictures[^1], "then shows");
        Assert.Near(10, vm.PlayheadOutput, 1e-9, "the playhead goes on from the cut");
        Assert.Near(0.5, session.Mix!.Gains[0], 1e-9, "at its sound level as it is now");

        session.Positions[^1](29);
        Assert.Equal(1, session.Queued.Count, "the last part: nothing to read ahead");
        session.End();
        Assert.True(!session.Playing, "stops at the end");
    });

    /// <summary>
    /// Moving through the clip while it plays: a click plays on from there, a drag waits until the mouse is let go,
    /// and the arrow keys step a second back or on. Paused, it stays paused.
    /// </summary>
    [Test]
    public static void Seeking_while_playing_plays_on_from_there() => OnSta(() =>
    {
        var vm = Video();
        var session = new FakeSession();
        using var playback = new EditorPlayback(vm, _ => { }, _ => { }, session);
        vm.KeyCommand("Space");
        Assert.True(session.Playing && session.Starts.Count == 1, "playing");
        session.Positions[0](2);
        Assert.Near(2, vm.PlayheadOutput, 1e-9, "the playhead follows");

        vm.BeginSeek();
        vm.PlayheadOutput = 10;
        vm.EndSeek();
        Assert.True(session.Playing, "still playing after a click");
        Assert.Near(10, session.Starts[^1], 1e-9, "from where the timeline was clicked");
        session.Positions[0](2.1);
        Assert.Near(10, vm.PlayheadOutput, 1e-9, "the old run no longer moves the playhead");

        vm.BeginSeek();
        Assert.True(!session.Playing, "waits while dragging");
        vm.PlayheadOutput = 15;
        vm.PlayheadOutput = 20;
        Assert.True(!session.Playing, "still waiting");
        vm.EndSeek();
        Assert.True(session.Playing, "plays again when let go");
        Assert.Near(20, session.Starts[^1], 1e-9, "from where the drag ended");

        Assert.True(vm.KeyCommand("Right"), "the right arrow is used");
        Assert.Near(21, session.Starts[^1], 1e-9, "a second on");
        vm.KeyCommand("Left");
        vm.KeyCommand("Left");
        Assert.Near(19, session.Starts[^1], 1e-9, "two seconds back");

        vm.KeyCommand("Space");
        Assert.True(!session.Playing, "paused");
        int starts = session.Starts.Count;
        vm.KeyCommand("Right");
        Assert.True(!session.Playing && session.Starts.Count == starts, "seeking while paused does not play");
        Assert.Near(20, vm.PlayheadOutput, 1e-9, "but moves");
    });

    internal static System.Windows.Media.Imaging.RenderTargetBitmap Shot(System.Windows.FrameworkElement element, int width, int height)
    {
        element.Measure(new System.Windows.Size(width, height));
        element.Arrange(new System.Windows.Rect(0, 0, width, height));
        element.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(element);
        return bitmap;
    }

    internal static byte[] Pixels(System.Windows.Media.Imaging.BitmapSource bitmap)
    {
        var bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(bytes, bitmap.PixelWidth * 4, 0);
        return bytes;
    }

    /// <summary>
    /// While the clip plays, the playhead moves 60 times a second: only the playhead moves, the timeline is not drawn
    /// again (it was, every frame), and the picture is exactly what drawing it all again gives.
    /// </summary>
    [Test]
    public static void Moving_the_playhead_moves_only_the_playhead() => OnSta(() =>
    {
        var vm = Video();
        vm.Apply(vm.Project.SplitAt(10).With(new TextItem(Guid.NewGuid(), 2, 20, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box)));
        var timeline = new EditTimeline(vm);
        Shot(timeline, 900, 220);
        int renders = timeline.Renders;
        for (int i = 1; i <= 30; i++)
            vm.PlayheadOutput = i * 0.5;
        var moved = Shot(timeline, 900, 220);
        Assert.Equal(renders, timeline.Renders, "the timeline is not drawn again while the playhead moves");

        var fresh = Video();
        fresh.Apply(vm.Project);
        fresh.PlayheadOutput = 15;
        var drawn = Shot(new EditTimeline(fresh), 900, 220);
        Assert.True(Pixels(moved).SequenceEqual(Pixels(drawn)), "the same picture as drawing it all again");

        vm.TimelineZoom = 10;
        Shot(timeline, 900, 220);
        int zoomed = timeline.Renders;
        vm.PlayheadOutput = 29;
        Shot(timeline, 900, 220);
        Assert.True(timeline.Renders > zoomed, "zoomed in, a playhead leaving the view scrolls it (drawn again)");
    });

    /// <summary>The picture's overlay is drawn again only when what shows changes (an item comes or goes), not every frame.</summary>
    [Test]
    public static void The_overlay_redraws_only_when_what_shows_changes() => OnSta(() =>
    {
        var vm = Video();
        vm.Apply(vm.Project.With(new TextItem(Guid.NewGuid(), 2, 20, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box)));
        var canvas = new EditCanvas(vm);
        vm.PlayheadOutput = 3;
        Shot(canvas, 640, 360);
        int renders = canvas.Renders;
        for (int i = 0; i < 20; i++)
            vm.PlayheadOutput = 3 + i * 0.5;
        Shot(canvas, 640, 360);
        Assert.Equal(renders, canvas.Renders, "the text shows all along: not drawn again");
        vm.PlayheadOutput = 25;
        Shot(canvas, 640, 360);
        Assert.Equal(renders + 1, canvas.Renders, "the text is gone: drawn again once");
    });

    /// <summary>A tile or button reached with Tab keeps its arrows (to walk through them); a clicked one leaves them to the playhead.</summary>
    [Test]
    public static void A_tile_reached_with_tab_keeps_its_arrows() => OnSta(() =>
    {
        Assert.True(EditorView.KeepsArrows(new System.Windows.Controls.Slider(), fromKeyboard: false), "a slider always");
        Assert.True(EditorView.KeepsArrows(new System.Windows.Controls.RadioButton(), fromKeyboard: true), "a tile reached with Tab");
        Assert.True(!EditorView.KeepsArrows(new System.Windows.Controls.RadioButton(), fromKeyboard: false), "a clicked tile: the playhead");
        Assert.True(EditorView.KeepsArrows(new System.Windows.Controls.Primitives.Thumb(), fromKeyboard: true), "a divider reached with Tab: its own arrows move it");
        Assert.True(!EditorView.KeepsArrows(new System.Windows.Controls.Primitives.Thumb(), fromKeyboard: false), "a divider held by the mouse: the playhead");
        Assert.True(!EditorView.KeepsArrows(new System.Windows.Controls.Border(), fromKeyboard: true), "anything else: the playhead");
        Assert.True(!EditorView.KeepsArrows(null, fromKeyboard: true), "nothing focused: the playhead");
    });

    /// <summary>
    /// Holding an arrow key while the clip plays moves the playhead without starting the player on every repeat
    /// (it restarted about 30 times a second): it waits while the key is held and plays on once when let go.
    /// </summary>
    [Test]
    public static void Holding_an_arrow_plays_on_once_when_let_go() => OnSta(() =>
    {
        var vm = Video();
        var session = new FakeSession();
        using var playback = new EditorPlayback(vm, _ => { }, _ => { }, session);
        vm.KeyCommand("Space");
        int starts = session.Starts.Count;
        vm.KeyCommand("Shift+Right");
        Assert.Equal(starts + 1, session.Starts.Count, "the first press plays on from there");
        for (int i = 0; i < 30; i++)
            vm.KeyCommand("Shift+Right", repeat: true);
        Assert.Equal(starts + 1, session.Starts.Count, "no start on each repeat");
        Assert.True(!session.Playing, "waits while the key is held");
        Assert.Near(3.1, vm.PlayheadOutput, 1e-6, "the playhead moved all the way");
        vm.KeyReleased();
        Assert.True(session.Playing && session.Starts.Count == starts + 2, "plays on once when let go");
        Assert.Near(3.1, session.Starts[^1], 1e-6, "from where the key was let go");
        vm.KeyReleased();
        Assert.Equal(starts + 2, session.Starts.Count, "a second release does nothing");

        vm.KeyCommand("Space");
        vm.Apply(vm.Project.SplitAt(10).SplitAt(20));
        vm.PlayheadOutput = 0;
        vm.KeyCommand("Space");
        int again = session.Starts.Count;
        vm.KeyCommand("Down");
        Assert.Equal(again + 1, session.Starts.Count, "a jump plays on from the cut");
        vm.KeyCommand("Down", repeat: true);
        Assert.True(!session.Playing && session.Starts.Count == again + 1, "a held jump waits");
        vm.KeyReleased();
        Assert.True(session.Playing && session.Starts.Count == again + 2, "and plays on once when let go");
        Assert.Near(20, session.Starts[^1], 1e-6, "from the second cut");
    });

    /// <summary>The preview's loudness is the listener's own: heard at once and at the next play, and never in the edit.</summary>
    [Test]
    public static void The_previews_loudness_is_the_listeners_own() => OnSta(() =>
    {
        var vm = Video();
        var session = new FakeSession();
        using var playback = new EditorPlayback(vm, _ => { }, _ => { }, session);
        var edit = vm.Project;
        vm.KeyCommand("Space");
        double full = session.Volume;
        Assert.True(full > 0, "heard at the edit's own level");

        playback.Listening = 0.25;
        Assert.Near(full * 0.25, session.Volume, 1e-9, "turned down while playing, at once");
        vm.KeyCommand("Space");
        vm.KeyCommand("Space");
        Assert.True(session.Playing, "playing again");
        Assert.Near(full * 0.25, session.Volume, 1e-9, "the next play starts as loud as it was left");
        playback.Listening = 0;
        Assert.Near(0, session.Volume, 1e-9, "muted");
        Assert.True(vm.Project == edit, "the edit itself is as it was");
    });

    /// <summary>
    /// Changing things while the clip plays keeps it playing: a text's colour, size or font (drawn over the picture),
    /// a blur box (in the playing pictures at once) and the sound level go on without a stop; a cut plays on with the
    /// new parts.
    /// </summary>
    [Test]
    public static void Editing_while_playing_keeps_playing() => OnSta(() =>
    {
        var vm = Video();
        var session = new FakeSession();
        using var playback = new EditorPlayback(vm, _ => { }, _ => { }, session);
        var text = new TextItem(Guid.NewGuid(), 0, 30, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        vm.Apply(vm.Project.With(text));
        vm.SelectedItem = text;
        vm.KeyCommand("Space");
        int starts = session.Starts.Count;

        vm.TextColor = "#FFD54A";
        vm.TextSize = 0.09;
        vm.Fonts.Single(f => f.Key == "lalezar").IsSelected = true;
        Assert.True(session.Playing && session.Starts.Count == starts, "a text restyled: still playing, not started again");

        vm.Apply(vm.Project.With(new BlurItem(Guid.NewGuid(), 0, 30, new System.Windows.Rect(0, 0, 0.5, 1))));
        Assert.True(session.Playing && session.Starts.Count == starts, "a blur added: still playing");
        const int w = 1280, h = 720; // the preview's size for a 16:9 clip
        var pixels = new byte[w * h * 4];
        for (int i = 0; i < pixels.Length; i += 4)
            pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)(i / 4 % 2 == 0 ? 0 : 255); // stripes
        var before = (byte[])pixels.Clone();
        session.Filters[^1]!(pixels, 1.0);
        int row = h / 2 * w * 4;
        Assert.True(!pixels.AsSpan(row, w * 2).SequenceEqual(before.AsSpan(row, w * 2)), "the left half of the playing picture is blurred at once");
        Assert.True(pixels.AsSpan(row + w * 3, w).SequenceEqual(before.AsSpan(row + w * 3, w)), "the right half is not");

        vm.ClipTracks[0].Level = 0.3;
        vm.ClipTracks[1].Level = 0.3;
        Assert.True(session.Playing && session.Starts.Count == starts, "sound levels: still playing");
        Assert.Equal("0.3,0.3", string.Join(",", session.Mix!.Gains), "game and mic at their new levels");
        Assert.Near(1, session.Volume, 1e-9, "mixed at their own levels");

        vm.Apply(vm.Project.SplitAt(20).DeleteSegmentAt(25));
        Assert.True(session.Playing && session.Starts.Count == starts + 1, "a cut: plays on with the new parts");
    });

    /// <summary>Typing a text looks like the text: its own plain box (not a settings field with a clear button).</summary>
    [Test]
    public static void Typing_a_text_looks_like_the_text() => OnSta(() =>
    {
        var outlined = new TextItem(Guid.NewGuid(), 0, 5, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFD54A", 0.06, TextEffect.Outline, "lalezar");
        var editor = EditCanvas.TextEditor(outlined, 40);
        Assert.True(editor.OverridesDefaultStyle && editor.Template?.VisualTree != null, "its own plain look");
        Assert.Equal(System.Windows.Media.Colors.Transparent, ((System.Windows.Media.SolidColorBrush)editor.Background).Color, "no box behind an outlined text");
        Assert.Equal(TextFonts.For("lalezar").Family, editor.FontFamily, "in its font");
        var boxed = EditCanvas.TextEditor(outlined with { Effect = TextEffect.Box }, 40);
        Assert.True(((System.Windows.Media.SolidColorBrush)boxed.Background).Color.A > 0, "a boxed text keeps its box");
    });

    /// <summary>
    /// Space pressed in the middle of a drag plays at once; letting go then does not start it a second time (two players
    /// at once could free a colour filter still in use). A drag to the very end while playing stays there.
    /// </summary>
    [Test]
    public static void Space_during_a_drag_plays_once() => OnSta(() =>
    {
        var vm = Video();
        var session = new FakeSession();
        using var playback = new EditorPlayback(vm, _ => { }, _ => { }, session);
        vm.KeyCommand("Space");
        vm.BeginSeek();
        vm.PlayheadOutput = 12;
        vm.KeyCommand("Space");
        int starts = session.Starts.Count;
        Assert.True(session.Playing, "Space plays");
        vm.EndSeek();
        Assert.Equal(starts, session.Starts.Count, "letting go does not start it again");

        vm.BeginSeek();
        vm.PlayheadOutput = vm.Project.OutputDuration;
        vm.EndSeek();
        Assert.True(!session.Playing, "dragged to the end: it stays there, paused");
        Assert.Near(vm.Project.OutputDuration, vm.PlayheadOutput, 1e-9, "at the end");
    });

    /// <summary>
    /// After a slider was used, the arrow keys still move through the clip once the timeline is clicked (it takes the
    /// keyboard), and a slider that does get an arrow moves a small step, not a tenth of everything.
    /// </summary>
    [Test]
    public static void The_timeline_takes_the_keys_and_sliders_step_finely() => OnSta(() =>
    {
        Assert.True(new EditTimeline(Video()).Focusable, "the timeline can take the keyboard");
        string xaml = string.Concat(EditorXaml.Files().Select(File.ReadAllText));
        var sliders = System.Text.RegularExpressions.Regex.Matches(xaml, "<Slider[^>]*>");
        Assert.True(sliders.Count >= 6, "the editor's sliders");
        // Its own step, or the sound tracks' style, which sets one.
        var trackStyle = System.Text.RegularExpressions.Regex.Match(xaml, "<Style x:Key=\"TrackSlider\".*?</Style>", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(trackStyle.Value.Contains("Property=\"SmallChange\"", StringComparison.Ordinal), "the sound tracks' sliders step finely");
        foreach (System.Text.RegularExpressions.Match slider in sliders)
            Assert.True(slider.Value.Contains("SmallChange=", StringComparison.Ordinal) || slider.Value.Contains("{StaticResource TrackSlider}", StringComparison.Ordinal),
                "a fine arrow step: " + slider.Value[..Math.Min(90, slider.Value.Length)]);
    });

    /// <summary>
    /// The timeline's pointer says what a click does: a line on the ruler and empty room (moves the playhead), a hand on a
    /// row's name or a part (the arrow: it chooses), a two-way arrow on an item's end (drag its time), four arrows on an item (drag it).
    /// </summary>
    [Test]
    public static void The_timeline_pointer_says_what_a_click_does()
    {
        var text = new TextItem(Guid.NewGuid(), 10, 20, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var p = EditProject.For(@"C:\Clips\a.mp4", 30).With(text);
        var layout = new TimelineLayout(p, Layers.Build(p), TimelineLayout.DefaultHeadWidth + 900 + TimelineLayout.EndPad);
        double textY = layout.RowTop(0) + layout.RowHeightOf(0) / 2, videoY = layout.RowTop(layout.VideoIndex) + 20;
        Assert.Near(TimelineLayout.DefaultHeadWidth + 300, layout.XOf(10), 1e-9, "10 s of 30 on a 900 px lane");
        Assert.Equal(System.Windows.Input.Cursors.IBeam, EditTimeline.CursorAt(layout, new System.Windows.Point(TimelineLayout.DefaultHeadWidth + 130, 8)), "the ruler: a line");
        Assert.Equal(System.Windows.Input.Cursors.Arrow, EditTimeline.CursorAt(layout, new System.Windows.Point(TimelineLayout.DefaultHeadWidth + 130, videoY)), "a part");
        Assert.Equal(System.Windows.Input.Cursors.SizeWE, EditTimeline.CursorAt(layout, new System.Windows.Point(layout.PartBox(0).Right - 3, videoY)), "a part's end trims it");
        Assert.Equal(System.Windows.Input.Cursors.Arrow, EditTimeline.CursorAt(layout, new System.Windows.Point(40, textY)), "a row's name");
        Assert.Equal(System.Windows.Input.Cursors.IBeam, EditTimeline.CursorAt(layout, new System.Windows.Point(layout.XOf(4), textY)), "beside the bar");
        Assert.Equal(System.Windows.Input.Cursors.SizeWE, EditTimeline.CursorAt(layout, new System.Windows.Point(layout.XOf(10) + 1, textY)), "its start");
        Assert.Equal(System.Windows.Input.Cursors.SizeWE, EditTimeline.CursorAt(layout, new System.Windows.Point(layout.XOf(20) - 2, textY)), "its end");
        Assert.Equal(System.Windows.Input.Cursors.SizeAll, EditTimeline.CursorAt(layout, new System.Windows.Point(layout.XOf(15), textY)), "on the bar: drag it");
        Assert.Equal(0, layout.RowAt(textY), "the text row, over the video");
        Assert.Equal(-1, layout.RowAt(8), "the ruler");
    }

    /// <summary>Zoomed in, the clip is wider than the lane and scrolls sideways; x and time stay each other's inverse.</summary>
    [Test]
    public static void Zoom_and_scroll_map_time_to_x()
    {
        var p = EditProject.For("c.mp4", 30);
        var layout = new TimelineLayout(p, Layers.Build(p), TimelineLayout.DefaultHeadWidth + 900 + TimelineLayout.EndPad, zoom: 2, scroll: 450);
        Assert.Near(1800, layout.ContentWidth, 1e-9, "twice as wide");
        Assert.Near(900, layout.MaxScroll, 1e-9, "scrolls as far as the extra width");
        Assert.Near(TimelineLayout.DefaultHeadWidth + 450, layout.XOf(15), 1e-9, "the middle of the clip after scrolling half a lane");
        Assert.Near(15, layout.OutputAt(TimelineLayout.DefaultHeadWidth + 450), 1e-9, "and back");
        Assert.Near(450, TimelineLayout.ScrollToShow(layout, 15), 1e-9, "already on screen: no scroll");
        Assert.Near(1800 * 28 / 30.0 - 900 * 0.9, TimelineLayout.ScrollToShow(layout, 28), 1e-9, "off to the right: scrolled so it shows near the end");
    }

    /// <summary>A new text left empty goes away when something else is chosen, and that other thing stays chosen.</summary>
    [Test]
    public static void Choosing_another_item_after_an_empty_new_text_keeps_it_chosen() => OnSta(() =>
    {
        var vm = Video();
        var canvas = new EditCanvas(vm);
        var other = TextAt(0.6, 0.6, 0.2, 0.1);
        vm.Apply(vm.Project.With(other));
        vm.AddTextCommand.Execute(null);
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); // typing opens
        vm.Select(other);
        Assert.Equal(1, vm.Project.Items.Count, "the empty text is gone");
        Assert.Equal(other.Id, vm.SelectedItem?.Id, "the other text is chosen");
    });

    /// <summary>The inspector never scrolls: when its page does not fit, the optional lines (labels, hints) go, the last first.</summary>
    [Test]
    public static void The_inspector_leaves_out_optional_lines_instead_of_scrolling() => OnSta(() =>
    {
        System.Windows.Controls.Border Line(double height, bool optional)
        {
            var line = new System.Windows.Controls.Border { Height = height };
            FitPanel.SetOptional(line, optional);
            return line;
        }
        var panel = new FitPanel();
        var label = Line(20, optional: true);
        var tiles = Line(40, optional: false);
        var hint = Line(30, optional: true);
        var slider = Line(30, optional: false);
        foreach (var child in new[] { label, tiles, hint, slider })
            panel.Children.Add(child);
        panel.Measure(new System.Windows.Size(200, 1000));
        Assert.True(panel.LeftOut.Count == 0 && panel.DesiredSize.Height == 120, "room for all");
        panel.Measure(new System.Windows.Size(200, 95));
        Assert.True(panel.LeftOut.Count == 1 && panel.LeftOut.Contains(hint), "the hint goes first (the last optional line)");
        panel.Measure(new System.Windows.Size(200, 75));
        Assert.True(panel.LeftOut.Count == 2 && panel.DesiredSize.Height == 70, "then the label; the settings always stay");
    });

    /// <summary>A big block with a smaller stand-in (the look tiles): when room runs short the stand-in shows instead.</summary>
    [Test]
    public static void A_block_gives_way_to_its_smaller_stand_in() => OnSta(() =>
    {
        System.Windows.Controls.Border Line(double height) => new() { Height = height };
        var panel = new FitPanel();
        var speed = Line(100);
        var bigLooks = Line(100);
        var smallLooks = Line(40);
        var sound = Line(50);
        FitPanel.SetOptional(bigLooks, true);
        FitPanel.SetStandIn(smallLooks, true);
        foreach (var child in new[] { speed, bigLooks, smallLooks, sound })
            panel.Children.Add(child);
        panel.Measure(new System.Windows.Size(200, 1000));
        Assert.True(panel.LeftOut.Count == 1 && panel.LeftOut.Contains(smallLooks) && panel.DesiredSize.Height == 250, "room: the big tiles, not the stand-in");
        panel.Measure(new System.Windows.Size(200, 200));
        Assert.True(panel.LeftOut.Count == 1 && panel.LeftOut.Contains(bigLooks) && panel.DesiredSize.Height == 190, "short: the small tiles instead");
    });

    /// <summary>
    /// What goes first when room runs short: the lowest priority (a hint, a label), then the next (the sound rows give way
    /// to two columns), and among equals the last first.
    /// </summary>
    [Test]
    public static void Lines_are_left_out_in_their_priority() => OnSta(() =>
    {
        System.Windows.Controls.Border Line(double height, bool optional = false, int priority = 0)
        {
            var line = new System.Windows.Controls.Border { Height = height };
            FitPanel.SetOptional(line, optional);
            FitPanel.SetPriority(line, priority);
            return line;
        }
        var panel = new FitPanel();
        var speedTiles = Line(20, optional: true, priority: 2);
        var slider = Line(40);
        var sound = Line(60, optional: true, priority: 1);
        var twoColumns = Line(30);
        FitPanel.SetStandIn(twoColumns, true);
        var hint = Line(20, optional: true);
        foreach (var child in new[] { speedTiles, slider, sound, twoColumns, hint })
            panel.Children.Add(child);
        panel.Measure(new System.Windows.Size(200, 120));
        Assert.True(panel.LeftOut.Count == 2 && panel.LeftOut.Contains(hint), "the hint first");
        panel.Measure(new System.Windows.Size(200, 100));
        Assert.True(panel.LeftOut.Contains(sound) && !panel.LeftOut.Contains(twoColumns) && !panel.LeftOut.Contains(speedTiles),
            "then the sound rows give way to two columns, before the speed tiles go");
        panel.Measure(new System.Windows.Size(200, 75));
        Assert.True(panel.LeftOut.Contains(speedTiles) && panel.DesiredSize.Height == 70, "the speed tiles last");
    });

    /// <summary>Items at the same time in one row share it in thinner layers: each bar shows and can be pressed.</summary>
    [Test]
    public static void Overlapping_bars_share_their_row_in_layers()
    {
        TextItem Text(double start, double end) =>
            new(Guid.NewGuid(), start, end, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var whole = Text(0, 30);
        var early = Text(2, 8);
        var late = Text(20, 28);
        var p = EditProject.For("c.mp4", 30).With(whole).With(early).With(late);
        var layout = new TimelineLayout(p, Layers.Build(p), TimelineLayout.DefaultHeadWidth + 900 + TimelineLayout.EndPad);
        var bars = Enumerable.Range(0, 3).SelectMany(layout.Bars).ToDictionary(b => b.Bar.Item.Id, b => b.Box);
        Assert.True(bars[early.Id].Bottom <= bars[whole.Id].Top + 1e-9, "each text its own layer (the newer above): the two at 2..8 do not cover each other");
        double y = (bars[early.Id].Top + bars[early.Id].Bottom) / 2;
        Assert.Equal(early.Id, layout.BarAt(new System.Windows.Point(layout.XOf(5), y))?.Bar.Item.Id, "the early one can be pressed");
        double y2 = (bars[whole.Id].Top + bars[whole.Id].Bottom) / 2;
        Assert.Equal(whole.Id, layout.BarAt(new System.Windows.Point(layout.XOf(5), y2))?.Bar.Item.Id, "and the long one beside it");
    }

    /// <summary>
    /// A bar shows its kind in the kind palette (whatever colour the item is), mixed 34 % into the panel so its white words
    /// read, and a Phosphor icon of its kind (blur is striped).
    /// </summary>
    [Test]
    public static void Bars_show_their_kind_in_quiet_colours()
    {
        var green = new TextItem(Guid.NewGuid(), 0, 5, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#3DDC84", 0.06, TextEffect.Box);
        var caption = green with { Id = Guid.NewGuid(), Group = Guid.NewGuid() };
        var pink = new StrokeItem(Guid.NewGuid(), 0, 5, [[new System.Windows.Point(0, 0), new System.Windows.Point(0.1, 0.1)]], "#F48BA4", 0.01);
        var arrow = new ShapeItem(Guid.NewGuid(), 0, 5, ShapeKind.Arrow, new System.Windows.Point(0, 0), new System.Windows.Point(0.1, 0.1), "#4FC3F7", 0.01);
        var blur = new BlurItem(Guid.NewGuid(), 0, 5, new System.Windows.Rect(0, 0, 0.2, 0.2));
        var sound = new SoundItem(Guid.NewGuid(), 0, 5, "s.wav");
        var image = new ImageItem(Guid.NewGuid(), 0, 5, "logo.png", new System.Windows.Rect(0, 0, 0.2, 0.2));
        static string Hex(System.Windows.Media.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        Assert.Equal("#F48BA4,#B79CF2,#F2B56B,#B79CF2,#8F7F7C,#93D78E,#6FD3C1",
            string.Join(",", new EditItem[] { green, caption, pink, arrow, blur, sound, image }.Select(i => Hex(EditTimeline.KindColour(i)))),
            "text rose, captions and shapes violet, lines amber, blur warm grey, sound green, image teal (spec §7)");
        Assert.Equal("#84B4F6", Hex(EditTimeline.VideoColour), "the video blue");
        Assert.Equal("#69424A,#554864,#695036,#473E3C,#485C42,#3C5A53",
            string.Join(",", new EditItem[] { green, caption, pink, blur, sound, image }.Select(i => Hex(EditTimeline.BarFill(i)))),
            "each mixed 34 % into the panel (#221C1B)");
        foreach (var c in new EditItem[] { green, caption, pink, blur, sound, image }.Select(EditTimeline.BarFill))
            Assert.True(c.R * 0.299 + c.G * 0.587 + c.B * 0.114 < 100, $"dark enough for its white words: {c}");
        var glyphs = new EditItem[] { green, caption, pink, arrow, blur }.Select(EditTimeline.BarGlyph).ToList();
        Assert.Equal(5, glyphs.Distinct().Count(), "a text, a caption, a line, an arrow and a blur each have their own icon");
        Assert.True(glyphs.All(Kairos.Ui.Phosphor.Names.Contains), "Phosphor icons: " + string.Join(",", glyphs));
        Assert.True(EditTimeline.IsStriped(blur) && !EditTimeline.IsStriped(arrow), "blur is striped, a shape is not");
    }

    static TextItem TextBetween(double start, double end, Guid? group = null) =>
        new(Guid.NewGuid(), start, end, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box, "segoe", group);

    static EditorViewModel WithTexts(out List<TextItem> texts, int count = 5)
    {
        var vm = Video();
        texts = Enumerable.Range(0, count).Select(i => TextBetween(i * 3, i * 3 + 2)).ToList();
        var p = vm.Project;
        foreach (var t in texts)
            p = p.With(t);
        vm.Apply(p);
        return vm;
    }

    static string Chosen(EditorViewModel vm, List<TextItem> texts) =>
        string.Join(",", texts.Select((t, i) => vm.IsChosen(t) ? i.ToString() : null).OfType<string>());

    /// <summary>Shift chooses all in between (in one row), Ctrl adds or takes out one, Ctrl on a row's name adds the row.</summary>
    [Test]
    public static void Shift_chooses_all_in_between_and_ctrl_adds_one()
    {
        var vm = WithTexts(out var texts);
        vm.Select(texts[0]);
        vm.SelectRange(texts[3]);
        Assert.Equal("0,1,2,3", Chosen(vm, texts), "the first to the fourth");
        vm.Select(texts[4], add: true);
        vm.Select(texts[1], add: true);
        Assert.Equal("0,2,3,4", Chosen(vm, texts), "Ctrl: one in, one out");
        var line = new StrokeItem(Guid.NewGuid(), 0, 5, [[new System.Windows.Point(0, 0), new System.Windows.Point(0.1, 0.1)]], "#F48BA4", 0.01);
        vm.Apply(vm.Project.With(line));
        vm.SelectRow(TimelineRow.Text);
        vm.SelectRow(TimelineRow.Draw, add: true);
        Assert.True(vm.SelectedItems.Count == 6, "Ctrl on a row's name adds that row");
        vm.SelectPart(0);
        vm.PlayheadOutput = 10;
        vm.KeyCommand("S");
        vm.PlayheadOutput = 20;
        vm.KeyCommand("S");
        vm.SelectPart(0);
        vm.SelectPartRange(2);
        Assert.Equal("0,1,2", string.Join(",", vm.SelectedParts.OrderBy(i => i)), "parts too");
    }

    [Test]
    public static void Ctrl_A_chooses_everything()
    {
        var vm = Video();
        vm.PlayheadOutput = 10;
        vm.KeyCommand("S");
        vm.KeyCommand("Ctrl+A");
        Assert.Equal(2, vm.SelectedParts.Count, "no items: every part");
        var both = WithTexts(out var texts, 3);
        both.KeyCommand("Ctrl+A");
        Assert.Equal("0,1,2", Chosen(both, texts), "every item");
    }

    /// <summary>A box dragged over the timeline chooses the bars it touches.</summary>
    [Test]
    public static void A_box_chooses_the_bars_it_touches()
    {
        var vm = WithTexts(out var texts);
        var layout = new TimelineLayout(vm.Project, vm.Rows, TimelineLayout.DefaultHeadWidth + 900 + TimelineLayout.EndPad);
        var box = new System.Windows.Rect(new System.Windows.Point(layout.XOf(4), layout.RowTop(0)), new System.Windows.Point(layout.XOf(10), layout.RowTop(layout.VideoIndex)));
        var hit = layout.ItemsIn(box).Select(i => texts.FindIndex(t => t.Id == i.Id)).OrderBy(i => i);
        Assert.Equal("1,2,3", string.Join(",", hit), "3..5, 6..8 and 9..11 cross 4..10");
        vm.SetChoice(layout.ItemsIn(box));
        Assert.Equal("1,2,3", Chosen(vm, texts), "chosen");
    }

    /// <summary>Q and W bring the chosen items' starts or ends to the playhead; with nothing chosen they cut the part there.</summary>
    [Test]
    public static void Q_and_W_trim_to_the_playhead()
    {
        var vm = Video();
        var a = TextBetween(2, 8);
        var b = TextBetween(4, 10);
        vm.Apply(vm.Project.With(a).With(b));
        vm.Select(a);
        vm.Select(b, add: true);
        vm.PlayheadOutput = 5;
        vm.KeyCommand("Q");
        Assert.True(vm.Project.Items.All(i => Math.Abs(i.Start - 5) < 1e-9), "both start at the playhead");
        vm.PlayheadOutput = 7;
        vm.KeyCommand("W");
        Assert.True(vm.Project.Items.All(i => Math.Abs(i.End - 7) < 1e-9), "both end there");
        vm.UndoCommand.Execute(null);
        Assert.True(vm.Project.Items.Any(i => Math.Abs(i.End - 10) < 1e-9), "one undo per key");
        vm.ClearChoice();
        vm.PlayheadOutput = 12;
        vm.KeyCommand("W");
        Assert.Near(12, vm.Project.OutputDuration, 1e-9, "nothing chosen: W cuts the clip after the playhead");
    }

    /// <summary>Q and W trim as dragging a bar's edge does: a caption's words stay where they are said, a sound stops with its file.</summary>
    [Test]
    public static void Q_and_W_trim_as_dragging_an_edge_does()
    {
        var vm = Video();
        var caption = TextBetween(2, 8) with { WordStarts = [0, 1, 3] };
        var sound = new SoundItem(Guid.NewGuid(), 1, 3, "s.wav") { FileSeconds = 4 };
        vm.Apply(vm.Project.With(caption).With(sound));
        vm.Select(caption);
        vm.PlayheadOutput = 3;
        vm.KeyCommand("Q");
        var trimmed = vm.Project.Items.OfType<TextItem>().Single();
        Assert.Equal("0,0,2", string.Join(",", trimmed.WordStarts!), "each word still said when it was: a second later from the new start");
        vm.ClearChoice();
        vm.Select(vm.Project.Items.OfType<SoundItem>().Single());
        vm.PlayheadOutput = 9;
        vm.KeyCommand("W");
        Assert.Near(5, vm.Project.Items.OfType<SoundItem>().Single().End, 1e-9, "no further than its 4 s file");
    }

    [Test]
    public static void Alt_arrows_move_the_chosen_in_time()
    {
        var vm = WithTexts(out var texts, 2);
        vm.Select(texts[1]);
        vm.KeyCommand("Alt+Right");
        vm.KeyCommand("Alt+Shift+Right");
        Assert.Near(3 + 1.1, vm.Project.Items.Single(i => i.Id == texts[1].Id).Start, 1e-6, "a tenth, then a second later");
        vm.KeyCommand("Alt+Left");
        Assert.Near(3 + 1.0, vm.Project.Items.Single(i => i.Id == texts[1].Id).Start, 1e-6, "and back a tenth");
    }

    /// <summary>Ctrl+C / Ctrl+V paste at the playhead; Ctrl+D puts copies right after; the copies are chosen.</summary>
    [Test]
    public static void Copy_paste_and_duplicate()
    {
        var vm = Video();
        var caption = TextBetween(2, 3, Guid.NewGuid());
        var title = TextBetween(4, 6);
        vm.Apply(vm.Project.With(caption).With(title));
        vm.Select(caption);
        vm.Select(title, add: true);
        vm.KeyCommand("Ctrl+C");
        vm.PlayheadOutput = 10;
        vm.KeyCommand("Ctrl+V");
        var pasted = vm.SelectedItems.OrderBy(i => i.Start).ToList();
        Assert.True(pasted.Count == 2 && vm.Project.Items.Count == 4, "two copies, chosen");
        Assert.True(Math.Abs(pasted[0].Start - 10) < 1e-9 && Math.Abs(pasted[1].Start - 12) < 1e-9, "at the playhead, as far apart as before");
        Assert.True(pasted.All(i => i is TextItem { Group: null }), "a pasted caption is a text of its own");
        vm.KeyCommand("Ctrl+D");
        var copies = vm.SelectedItems.OrderBy(i => i.Start).ToList();
        Assert.True(vm.Project.Items.Count == 6 && Math.Abs(copies[0].Start - 14) < 1e-9, "right after the chosen ones");
    }

    [Test]
    public static void Enter_types_in_the_chosen_text()
    {
        var vm = WithTexts(out var texts, 2);
        TextItem? typing = null;
        vm.TypeRequested += t => typing = t;
        vm.Select(texts[1]);
        vm.PlayheadOutput = 0.5;
        Assert.True(vm.KeyCommand("Enter"), "used");
        Assert.True(typing?.Id == texts[1].Id, "opened for typing");
        Assert.Near(3, vm.PlayheadOutput, 1e-9, "and on screen");
    }

    /// <summary>Ctrl+B splits like S; up and down jump between cuts and items' ends; Home and End to the ends.</summary>
    [Test]
    public static void Ctrl_B_splits_and_up_down_jump_between_edits()
    {
        var vm = Video();
        vm.Apply(vm.Project.With(TextBetween(4, 8)));
        vm.PlayheadOutput = 10;
        vm.KeyCommand("Ctrl+B");
        Assert.Equal(2, vm.Project.Kept.Count, "split");
        vm.PlayheadOutput = 5;
        vm.KeyCommand("Down");
        Assert.Near(8, vm.PlayheadOutput, 1e-9, "the text's end");
        vm.KeyCommand("Down");
        Assert.Near(10, vm.PlayheadOutput, 1e-9, "the cut");
        vm.KeyCommand("Up");
        vm.KeyCommand("Up");
        Assert.Near(4, vm.PlayheadOutput, 1e-9, "back to the text's start");
        vm.KeyCommand("End");
        Assert.Near(30, vm.PlayheadOutput, 1e-9, "the end");
        vm.KeyCommand("Home");
        Assert.Near(0, vm.PlayheadOutput, 1e-9, "the start");
    }

    [Test]
    public static void Zoom_keys_and_the_shortcuts_sheet()
    {
        var vm = Video();
        vm.KeyCommand("Ctrl+Plus");
        Assert.Near(1.25, vm.TimelineZoom, 1e-9, "closer");
        vm.KeyCommand("Ctrl+Plus");
        vm.KeyCommand("Ctrl+Minus");
        Assert.Near(1.25, vm.TimelineZoom, 1e-9, "and back");
        vm.KeyCommand("Backslash");
        Assert.Near(1, vm.TimelineZoom, 1e-9, "the whole clip");
        vm.KeyCommand("?");
        Assert.True(vm.ShowingShortcuts, "the shortcuts sheet");
        vm.KeyCommand("Escape");
        Assert.True(!vm.ShowingShortcuts && !vm.AskingDiscard, "Esc closes it first");
    }

    /// <summary>Chosen parts take a look of their own in the inspector; the whole clip's look then sets every part again.</summary>
    [Test]
    public static void Chosen_parts_get_their_own_look()
    {
        var vm = Video();
        vm.PlayheadOutput = 10;
        vm.KeyCommand("S");
        vm.SelectPart(1);
        vm.PartLooks.Single(l => l.Look == ColourLook.Mono).IsSelected = true;
        Assert.True(vm.Project.Kept[1].Look == ColourLook.Mono && vm.Project.Kept[0].Look == null, "that part alone");
        Assert.True(vm.PartLooks.Single(l => l.Look == ColourLook.Mono).IsSelected, "shown chosen");
        vm.PartLookStrength = 0.5;
        Assert.Near(0.5, vm.Project.Kept[1].LookStrength, 1e-9, "its strength");
        vm.ClearChoice();
        vm.Looks.Single(l => l.Look == ColourLook.Warm).IsSelected = true;
        Assert.True(vm.Project.Look == ColourLook.Warm && vm.Project.Kept.All(k => k.Look == null), "the whole clip: every part");
    }

    /// <summary>Over the picture: four arrows on an item (drag it), slanted arrows on the chosen one's corners, each tool its own.</summary>
    [Test]
    public static void The_picture_pointer_says_what_a_drag_does()
    {
        var vm = Video();
        var text = TextAt(0.1, 0.1, 0.3, 0.2);
        vm.Apply(vm.Project.With(text));
        var picture = new System.Windows.Rect(0, 0, 1000, 500);
        System.Windows.Point At(double x, double y) => new(x * 1000, y * 500);
        Assert.Equal(System.Windows.Input.Cursors.SizeAll, EditCanvas.HoverAt(vm, picture, At(0.2, 0.2)), "on a text: move it");
        Assert.Equal(System.Windows.Input.Cursors.Arrow, EditCanvas.HoverAt(vm, picture, At(0.8, 0.8)), "elsewhere: the arrow");
        vm.Select(text);
        Assert.Equal(System.Windows.Input.Cursors.SizeNWSE, EditCanvas.HoverAt(vm, picture, At(0.4, 0.3)), "its bottom right corner");
        Assert.Equal(System.Windows.Input.Cursors.SizeNESW, EditCanvas.HoverAt(vm, picture, At(0.4, 0.1)), "its top right corner");
        vm.DrawCommand.Execute(null);
        Assert.True(EditCanvas.HoverAt(vm, picture, At(0.2, 0.2)) == ThemeCursors.Get(ThemeCursors.Shape.Pen), "drawing: the pen");
        vm.BlurCommand.Execute(null);
        Assert.True(EditCanvas.HoverAt(vm, picture, At(0.2, 0.2)) == ThemeCursors.Get(ThemeCursors.Shape.BlurTool), "blur: its own");
    }

    /// <summary>
    /// Every shortcut on the sheet does something in the look it shows in (Simple's sheet leaves out what Simple has not), and
    /// every line of it reads in both languages.
    /// </summary>
    [Test]
    public static void Every_shortcut_on_the_sheet_works_and_reads_in_both_languages()
    {
        var lines = EditorShortcuts.Left.Concat(EditorShortcuts.Right).SelectMany(g => g.Lines).ToList();
        foreach (var look in new[] { EditorLook.Advanced, EditorLook.Simple })
            foreach (var line in lines.Where(l => l.Command != null))
            {
                var vm = WithTexts(out var texts, 3);
                vm.EditorLayout = look;
                vm.PlayheadOutput = 4;
                vm.Select(texts[1]); // a text chosen, the playhead on it
                if (vm.Lists(line))
                    Assert.True(vm.KeyCommand(line.Command!), $"{look}: does nothing: {line.Command}");
            }
        var advanced = WithTexts(out _, 3);
        Assert.True(lines.All(advanced.Lists), "a clip's Advanced lists every line");
        var simple = WithTexts(out _, 3);
        simple.EditorLayout = EditorLook.Simple;
        Assert.Equal("editor.marker.add, keys.shapesTool, keys.drawTool, keys.row, keys.nextTab, keys.prevTab", string.Join(", ", lines.Where(l => !simple.Lists(l)).Select(l => l.Label)),
            "a clip's Simple has no markers, no Shapes or Draw tile, no panel tabs and no names column");
        foreach (string language in new[] { "en", "ar" })
        {
            Text.Language = language;
            var keys = EditorShortcuts.Left.Concat(EditorShortcuts.Right).Select(g => g.Title)
                .Concat(lines.Select(l => l.Label)).Concat(lines.SelectMany(l => l.Keys).Where(k => k.StartsWith("t:", StringComparison.Ordinal)).Select(k => k[2..]));
            foreach (string key in keys)
                Assert.True(Text.Get(key) != key, $"no {language} words for {key}");
        }
        Text.Language = "en";
    }

    /// <summary>Dragging the end of one chosen bar moves the same end of every chosen bar by as much.</summary>
    [Test]
    public static void Dragging_one_end_changes_every_chosen_bar()
    {
        var a = TextBetween(2, 6);
        var b = TextBetween(10, 12);
        var p = EditProject.For("c.mp4", 30).With(a).With(b);
        var moved = TimelineMath.WithBarEdges(p, [a, b], a, start: false, output: 7);
        Assert.True(Math.Abs(moved.Single(i => i.Id == a.Id).End - 7) < 1e-9 && Math.Abs(moved.Single(i => i.Id == b.Id).End - 13) < 1e-9,
            "both a second longer");
    }

    /// <summary>Dragging a bar moves its item in time: the same length, never out of the clip.</summary>
    [Test]
    public static void Moving_a_bar_keeps_its_length_inside_the_clip()
    {
        var item = new TextItem(Guid.NewGuid(), 10, 14, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var p = EditProject.For("c.mp4", 30).With(item);
        var later = TimelineMath.MoveBar(p, item, 5);
        Assert.True(Math.Abs(later.Start - 15) < 1e-9 && Math.Abs(later.End - 19) < 1e-9, $"5 s later: {later.Start}..{later.End}");
        var end = TimelineMath.MoveBar(p, item, 100);
        Assert.True(Math.Abs(end.End - 30) < 1e-9 && Math.Abs(end.Start - 26) < 1e-9, $"stops at the end: {end.Start}..{end.End}");
        var start = TimelineMath.MoveBar(p, item, -100);
        Assert.True(Math.Abs(start.Start) < 1e-9 && Math.Abs(start.End - 4) < 1e-9, $"and at the start: {start.Start}..{start.End}");
    }

    /// <summary>The text tool's font and style show the chosen text's own, change it, and are used for new texts.</summary>
    [Test]
    public static void Text_fonts_and_styles_apply_to_the_chosen_text()
    {
        Kairos.App.Text.Language = "en";
        var vm = Video();
        Assert.True(vm.Fonts.Count == TextFonts.All.Count && vm.Fonts.Count(f => f.IsSelected) == 1, "every font, one chosen");
        var text = new TextItem(Guid.NewGuid(), 1, 3, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box, "segoe");
        vm.Apply(vm.Project.With(text));
        vm.SelectedItem = text;
        Assert.True(vm.TextFont == "segoe" && vm.TextEffect == TextEffect.Box, "shows the chosen text's own");
        vm.Fonts.Single(f => f.Key == "ruqaa").IsSelected = true;
        vm.TextEffect = TextEffect.Outline;
        var now = vm.Project.Items.OfType<TextItem>().Single();
        Assert.True(now.Font == "ruqaa" && now.Effect == TextEffect.Outline, $"restyled: {now.Font} {now.Effect}");
        Assert.Equal("ruqaa", vm.Fonts.Single(f => f.IsSelected).Key, "the tile follows");
    }

    [Test]
    public static void Undo_is_disabled_until_a_change()
    {
        var vm = Video();
        Assert.True(!vm.UndoCommand.CanExecute(null) && !vm.PrimaryCommand.CanExecute(null), "nothing to undo or save yet");
        vm.PlayheadOutput = 10;
        vm.KeyCommand("S");
        Assert.True(vm.UndoCommand.CanExecute(null) && vm.PrimaryCommand.CanExecute(null), "a change");
        vm.UndoCommand.Execute(null);
        Assert.Equal(1, vm.Project.Kept.Count, "undone");
        Assert.True(vm.RedoCommand.CanExecute(null), "and can be redone");
    }

    [Test]
    public static void Choosing_a_look_sets_it_with_its_strength()
    {
        var vm = Video();
        vm.LookCommand.Execute(ColourLook.Warm);
        vm.LookStrength = 0.4;
        vm.LookStrength = 0.6; // a slider drag: one step to undo
        Assert.Equal(ColourLook.Warm, vm.Project.Look, "look");
        Assert.Near(0.6, vm.Project.LookStrength, 1e-9, "strength");
        vm.UndoCommand.Execute(null);
        Assert.Equal(ColourLook.Warm, vm.Project.Look, "undo takes back the strength drag, not the look");
        Assert.Near(1, vm.Project.LookStrength, 1e-9, "full strength again");
    }

    [Test]
    public static void Muting_the_mic_sets_the_sound_levels()
    {
        Text.Language = "en";
        var vm = Video();
        Assert.True(vm.HasSeparateTracks, "game and mic for a Kairos clip");
        Assert.Equal("Game,Microphone", string.Join(",", vm.ClipTracks.Select(t => t.Name)), "a 1.0.1 clip: game and mic, as before");
        vm.ClipTracks[1].On = false;
        vm.ClipTracks[0].Level = 0.5;
        Assert.True(vm.Project.Sound.Tracks.Muted(1), "mic muted");
        Assert.Near(0.5, vm.Project.Sound.Tracks[0], 1e-9, "game level");
        Assert.Equal("0%", vm.ClipTracks[1].Label, "a muted track reads 0%");
        var one = Video(audioStreams: 1);
        Assert.True(!one.HasSeparateTracks && one.ClipTracks.Count == 0, "one track: one All slider");
        Assert.Equal("Sound", one.PartTracks.Single().Name, "and a part's whole sound");
    }

    /// <summary>A separate-sources clip: each of its own tracks by name, for the clip (level and switch) and for a part.</summary>
    [Test]
    public static void A_clip_with_its_own_tracks_lists_them_by_name()
    {
        Text.Language = "en";
        var layout = TrackLayout.Of(["Mix", "Game", "Discord", "Microphone", "Spotify"], 5);
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, EditorMode.Library, 16 / 9.0, 5, layout: layout);
        Assert.Equal("Game,Discord,Microphone,Spotify", string.Join(",", vm.ClipTracks.Select(t => t.Name)), "the clip's tracks");
        Assert.Equal("Game,Discord,Microphone,Spotify", string.Join(",", vm.PartTracks.Select(t => t.Name)), "the same for a part");
        vm.ClipTracks[1].On = false;
        Assert.True(vm.Project.Sound.Tracks.Muted(1), "Discord muted");
        vm.SelectPart(0);
        vm.PartTracks[3].Level = 0.5;
        Assert.Equal(0.5, vm.Project.Kept[0].Levels[3], "Spotify quieter in the part");
        Assert.Equal("50%", vm.PartTracks[3].Label, "shown as a percent");
    }

    /// <summary>Each track shows what it is: the game's controller, the microphone, an app's real logo (owner 2026-11-20).</summary>
    [Test]
    public static void Each_track_shows_what_it_is()
    {
        Text.Language = "en";
        string running = System.Diagnostics.Process.GetCurrentProcess().ProcessName; // an app track whose program runs now
        var layout = TrackLayout.Of(["Mix", "Game", "Discord", "Microphone", "Other sounds", "Spotify", running, "No Such App 7f3"], 8);
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), isPicture: false, EditorMode.Library, 16 / 9.0, 8, layout: layout);
        var t = vm.ClipTracks;
        Assert.True(t[0].Icon == "game-controller" && !t[0].HasMark, "the game: a controller");
        Assert.True(t[1].HasMark && t[4].HasMark, "Discord and Spotify: their real logos");
        Assert.True(t[2].Icon == "microphone" && !t[2].HasMark, "the microphone");
        Assert.True(t[3].Icon == "speaker-high" && !t[3].HasMark, "other sounds: a speaker");
        Assert.True(t[5].Mark is System.Windows.Media.Imaging.BitmapSource, "a running app: its program's own icon");
        Assert.True(t[6].Icon == "app-window" && !t[6].HasMark, "an app nobody has: an app's window");
        Assert.True(vm.PartTracks[5].HasMark, "a part's row too");
        vm.ChooseTrack(1, null);
        Assert.True(vm.PageLogo == t[1].Mark, "a chosen track's page: its logo by its title");
    }

    [Test]
    public static void A_picture_can_be_cropped_and_a_clip_has_a_timeline()
    {
        Text.Language = "en";
        Assert.True(Picture().CanCrop && !Picture().HasTimeline, "a picture: crop, no timeline");
        Assert.True(!Video().CanCrop && Video().HasTimeline, "a clip: a timeline, no crop");
        var clip = Video();
        clip.CropCommand.Execute(null);
        Assert.Equal(EditMode.None, clip.EditMode, "no crop mode for a clip");
    }

    /// <summary>Each pen line is its own item: the brush is for the next line, and a line chosen later changes alone.</summary>
    [Test]
    public static void Each_line_is_its_own_item_with_its_own_colour()
    {
        var vm = Video();
        vm.DrawCommand.Execute(null);
        Assert.True(vm.IsDrawMode && vm.IsLinePage, "drawing: the brush shows");
        vm.PlayheadOutput = 2;
        vm.PenColor = "#FF5A5A";
        var red = vm.AddStroke([new System.Windows.Point(0.1, 0.1), new System.Windows.Point(0.2, 0.2)]);
        vm.PenColor = "#4FC3F7";
        var blue = vm.AddStroke([new System.Windows.Point(0.3, 0.1), new System.Windows.Point(0.4, 0.2)]);
        StrokeItem Now(StrokeItem s) => vm.Project.Items.OfType<StrokeItem>().Single(i => i.Id == s.Id);
        Assert.Equal(2, vm.Project.Items.OfType<StrokeItem>().Count(), "two lines");
        Assert.True(Now(red).ColorHex == "#FF5A5A" && Now(blue).ColorHex == "#4FC3F7", "the brush changed only the next line");
        vm.ModeDoneCommand.Execute(null);
        vm.Select(Now(red));
        Assert.Equal("#FF5A5A", vm.PenColor, "the chosen line's own colour shows");
        vm.PenColor = "#3DDC84";
        Assert.True(Now(red).ColorHex == "#3DDC84" && Now(blue).ColorHex == "#4FC3F7", "the chosen line alone changes");
        vm.UndoCommand.Execute(null);
        Assert.Equal("#FF5A5A", Now(red).ColorHex, "undo takes the colour back");
    }

    static System.Windows.Controls.Button LibraryTile(EditorViewModel vm, LibraryTab tab, string name) =>
        LibraryPanes.For(vm, tab).Tiles.Single(t => System.Windows.Automation.AutomationProperties.GetName(t) == name);

    static void Press(System.Windows.Controls.Button tile) => tile.Command.Execute(tile.CommandParameter);

    /// <summary>A style tile of the library's Text tab adds a text in that style where the playhead is, chosen and ready to type.</summary>
    [Test]
    public static void A_text_style_tile_adds_a_text_at_the_playhead() => OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        SectionStackTests.Theme();
        var vm = Video();
        Assert.Equal("Plain,Box,Shadow,Outline,Glow,Neon,Pill,Word by word",
            string.Join(",", LibraryPanes.For(vm, LibraryTab.Text).Tiles.Select(System.Windows.Automation.AutomationProperties.GetName)), "a tile for each style");
        Assert.True(LibraryPanes.Tiles(vm, LibraryTab.Text).All(t => t.Thumb != null), "each shows the style as it draws");
        vm.PlayheadOutput = 12;
        Press(LibraryTile(vm, LibraryTab.Text, "Neon"));
        var text = vm.Project.Items.OfType<TextItem>().Single();
        Assert.True(text.Effect == TextEffect.Neon && Math.Abs(text.Start - 12) < 1e-6, $"a neon text from the playhead: {text.Effect} at {text.Start}");
        Assert.True(vm.SelectedItems.Single() == text && vm.TextEffect == TextEffect.Neon, "chosen, its page showing its style");
        vm.Words = "GG"; // typed: an empty new text goes when another is made
        vm.PlayheadOutput = 20;
        Press(LibraryTile(vm, LibraryTab.Text, "Pill"));
        Assert.Equal("Neon,Pill", string.Join(",", vm.Project.Items.OfType<TextItem>().OrderBy(t => t.Start).Select(t => t.Effect)), "the next tile adds another: the first keeps its style");
        vm.UndoCommand.Execute(null);
        Assert.Equal(1, vm.Project.Items.Count, "one undo takes the new text back");
    }));

    /// <summary>A transition tile goes on the cut nearest the playhead; a clip in one part has no cut to put it on.</summary>
    [Test]
    public static void A_transition_tile_goes_on_the_cut_nearest_the_playhead() => OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        SectionStackTests.Theme();
        var vm = Video();
        var fade = LibraryTile(vm, LibraryTab.Transitions, vm.Transitions.Single(t => t.Value == TransitionKind.Fade).Label);
        Assert.True(!fade.Command.CanExecute(fade.CommandParameter), "one part: no cut, the tiles wait");
        foreach (double at in new[] { 10.0, 20.0 })
        {
            vm.PlayheadOutput = at;
            vm.KeyCommand("S");
        }
        vm.PlayheadOutput = 18;
        Assert.True(fade.Command.CanExecute(fade.CommandParameter), "a split clip: they act");
        int near = vm.ChosenCut;
        Press(fade);
        Assert.Equal(TransitionKind.Fade, vm.Project.Kept[near].Transition, "on the cut nearest the playhead (the one at 0:20)");
        Assert.Equal(1, vm.Project.Kept.Count(k => k.Transition != TransitionKind.None), "and on no other");
        vm.PlayheadOutput = 9;
        Press(LibraryTile(vm, LibraryTab.Transitions, vm.Transitions.Single(t => t.Value == TransitionKind.Wipe).Label));
        Assert.True(vm.ChosenCut != near && vm.Project.Kept[vm.ChosenCut].Transition == TransitionKind.Wipe && vm.Project.Kept[near].Transition == TransitionKind.Fade,
            "the playhead near the other cut: that one, the first keeps its own");
    }));

    /// <summary>The library's Draw tiles turn the picture's tools on, a shape's tile with its shape; pressed again while on, off.</summary>
    [Test]
    public static void A_draw_tile_turns_its_tool_on() => OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        SectionStackTests.Theme();
        var vm = Video();
        Assert.Equal("Draw,Arrow,Circle,Rectangle,Blur,Zoom", string.Join(",", LibraryPanes.For(vm, LibraryTab.Draw).Tiles.Select(System.Windows.Automation.AutomationProperties.GetName)),
            "a clip's tools (crop is a screenshot's)");
        Assert.Equal("Draw,Arrow,Circle,Rectangle,Blur,Crop", string.Join(",", LibraryPanes.For(Picture(), LibraryTab.Draw).Tiles.Select(System.Windows.Automation.AutomationProperties.GetName)),
            "a screenshot's: crop, and no zoom over time");
        Press(LibraryTile(vm, LibraryTab.Draw, "Draw"));
        Assert.Equal(EditMode.Draw, vm.EditMode, "Draw");
        Press(LibraryTile(vm, LibraryTab.Draw, "Circle"));
        Assert.True(vm.EditMode == EditMode.Shapes && vm.ShapeKind == ShapeKind.Ellipse, "Circle: the shapes tool, drawing circles");
        Press(LibraryTile(vm, LibraryTab.Draw, "Arrow"));
        Assert.True(vm.EditMode == EditMode.Shapes && vm.ShapeKind == ShapeKind.Arrow, "Arrow: the same tool, arrows now");
        Press(LibraryTile(vm, LibraryTab.Draw, "Arrow"));
        Assert.Equal(EditMode.None, vm.EditMode, "pressed again while on: off");
        Press(LibraryTile(vm, LibraryTab.Draw, "Blur"));
        Assert.Equal(EditMode.Blur, vm.EditMode, "Blur");
        Press(LibraryTile(vm, LibraryTab.Draw, "Zoom"));
        Assert.Equal(EditMode.Zoom, vm.EditMode, "Zoom");
    }));

    /// <summary>Advanced's tool rail and its Add page gave way to the library (owner, 2026-11-21): nothing of them is left to press.</summary>
    [Test]
    public static void The_tool_rail_and_the_add_page_are_gone()
    {
        string view = System.IO.File.ReadAllText(EditorLayoutTests.SourceFile("Ui", "Edit", "EditorView.xaml"));
        foreach (string gone in new[] { "ToolStrip", "ToolRail", "TextTool", "ShapesTool", "DrawTool", "BlurTool", "CropTool", "ZoomTool", "AddMediaButton", "OnAddMedia" })
            Assert.True(!view.Contains(gone, StringComparison.Ordinal), gone + " is not in the page");
        Assert.True(!System.IO.File.ReadAllText(EditorLayoutTests.SourceFile("Ui", "Edit", "EditorSections.xaml")).Contains("AddSection", StringComparison.Ordinal), "no Add section");
        Assert.True(!Enum.GetNames<InspectorPage>().Contains("Add") && Enum.GetNames<InspectorPage>().Contains("Facts"), "no Add page: nothing chosen is the facts page");
        Assert.True(!System.IO.File.ReadAllText(EditorLayoutTests.SourceFile("App", "Lang", "en.json")).Contains("\"editor.page.add\"", StringComparison.Ordinal), "nor its word");
        var vm = Video();
        Assert.Equal("FactsSection", string.Join(",", vm.PageSections), "nothing chosen in Advanced: the facts alone");
    }

    /// <summary>The inspector shows what is chosen: the edit's facts, a part, texts, lines, several kinds, or a mode's brush.</summary>
    [Test]
    public static void The_inspector_shows_what_is_chosen()
    {
        Text.Language = "en";
        var vm = Video();
        Assert.True(vm.IsFactsPage && vm.PageTitle == "a", "nothing chosen: the edit's facts, under the clip's name");
        vm.PlayheadOutput = 10;
        vm.KeyCommand("S");
        Assert.True(vm.IsFactsPage && vm.SelectedParts.Count == 0, "a split keeps what was chosen: nothing, so still the edit's facts");
        vm.SelectPart(1);
        Assert.True(vm.IsPartPage && vm.SelectedParts.SequenceEqual([1]), "the part from the playhead pressed");
        Assert.Equal("Part 2", vm.PageTitle, "named");
        Assert.Equal((char)0x200E + "0:10 – 0:30" + (char)0x200E, vm.PageNote, "with its time, held left to right");
        string note = vm.PageNote;
        OnSta(() =>
        {
            var at = EditorLookTests.DrawnRightToLeft(note, "0:10", "0:30");
            Assert.True(at[0] < at[1], "drawn on an Arabic (right-to-left) line, the range still reads left to right");
        });
        var text = TextAt(0.1, 0.1, 0.2, 0.1);
        var shape = new ShapeItem(Guid.NewGuid(), 0, 30, ShapeKind.Arrow, new System.Windows.Point(0.5, 0.5), new System.Windows.Point(0.6, 0.6), "#FFFFFF", 0.01);
        vm.Apply(vm.Project.With(text).With(shape));
        vm.Select(text);
        Assert.True(vm.IsTextPage && vm.HasWords && vm.Words == "GG", "a text: its words and style");
        vm.Select(shape, add: true);
        Assert.True(vm.IsMixedPage && vm.PageNote == "2 selected", "two kinds: one colour for both");
        vm.MixedColor = "#FFD54A";
        Assert.True(vm.Project.Items.All(i => i is TextItem { ColorHex: "#FFD54A" } or ShapeItem { ColorHex: "#FFD54A" }), "both took it");
        vm.ShapesCommand.Execute(null);
        Assert.True(vm.IsShapePage && vm.SelectedItems.Count == 0, "a mode starts with nothing chosen");
        vm.KeyCommand("Escape");
        Assert.True(vm.IsFactsPage, "Esc leaves the mode");
    }

    /// <summary>A chosen part plays at its own speed with its own sound; the slider runs 0.25x..4x with 1x in the middle.</summary>
    [Test]
    public static void A_chosen_part_has_its_own_speed_and_sound()
    {
        var vm = Video();
        vm.PlayheadOutput = 10;
        vm.KeyCommand("S");
        vm.SelectPart(0);
        vm.Speeds.Single(s => s.Value == 2).IsSelected = true;
        Assert.Near(25, vm.Project.OutputDuration, 1e-9, "the first 10 s now take 5");
        Assert.True(vm.Speeds.Single(s => s.Value == 2).IsSelected, "the 2x button shows it");
        vm.PartTracks[0].Level = 1.5;
        vm.PartTracks[0].Level = 1.4; // a slider drag: one step
        Assert.True(vm.Project.Kept[0].Levels[0] == 1.4 && vm.Project.Kept[1].Levels[0] == 1, "only the chosen part is louder");
        Assert.Equal("140%", vm.PartTracks[0].Label, "shown as a percent");
        vm.UndoCommand.Execute(null);
        Assert.Equal(1.0, vm.Project.Kept[0].Levels[0], "one undo for the drag");
        vm.PartSpeedSlider = 0.5;
        Assert.Near(1, vm.PartSpeed, 1e-9, "the middle is normal speed");
        vm.PartSpeedSlider = 1;
        Assert.Near(4, vm.PartSpeed, 1e-9, "the end is 4x");
        vm.SelectRow(TimelineRow.Video);
        vm.Speeds.Single(s => s.Value == 0.5).IsSelected = true;
        Assert.True(vm.Project.Kept.All(k => k.Speed == 0.5), "the Video row's name chooses every part");
    }

    [Test]
    public static void Delete_removes_the_chosen_parts_or_items_and_keeps_one_part()
    {
        var vm = Video();
        vm.PlayheadOutput = 12;
        vm.KeyCommand("S");
        Assert.Equal("0..12, 12..30", string.Join(", ", vm.Project.Kept.Select(k => $"{k.Start:0.##}..{k.End:0.##}")), "split");
        vm.SelectPart(0);
        vm.KeyCommand("Delete");
        Assert.Equal("12..30", string.Join(", ", vm.Project.Kept.Select(k => $"{k.Start:0.##}..{k.End:0.##}")), "the chosen part is gone");
        vm.SelectPart(0);
        vm.KeyCommand("Delete");
        Assert.Equal(1, vm.Project.Kept.Count, "the last part stays");
        var a = TextAt(0.1, 0.1, 0.2, 0.1);
        var b = TextAt(0.5, 0.5, 0.2, 0.1);
        vm.Apply(vm.Project.With(a).With(b));
        vm.Select(a);
        vm.Select(b, add: true);
        vm.Select(a, add: true); // Shift-click again: out of the choice
        Assert.True(vm.SelectedItems.Count == 1 && vm.SelectedItem?.Id == b.Id, "b alone");
        vm.KeyCommand("Delete");
        Assert.True(vm.Project.Items.Count == 1 && vm.Project.Items[0].Id == a.Id, "only the chosen one is deleted");
        Assert.True(vm.IsFactsPage, "nothing chosen after");
    }

    /// <summary>Text adds a text in the middle at the playhead, chosen and open for typing (left empty, it goes with one undo).</summary>
    [Test]
    public static void Add_text_puts_a_text_in_the_middle_ready_to_type()
    {
        Text.Language = "en";
        var vm = Video();
        vm.PlayheadOutput = 4;
        TextItem? typing = null;
        vm.TypeRequested += t => typing = t;
        vm.AddTextCommand.Execute(null);
        var text = vm.Project.Items.OfType<TextItem>().Single();
        Assert.True(typing?.Id == text.Id && vm.SelectedItem?.Id == text.Id, "chosen and open for typing");
        Assert.Near(0.5, text.Box.X + text.Box.Width / 2, 1e-9, "in the middle across");
        Assert.Near(0.5, text.Box.Y + text.Box.Height / 2, 1e-9, "and up and down");
        Assert.Near(4, text.Start, 1e-9, "at the playhead");
        vm.Words = "GG WP";
        Assert.Equal("GG WP", vm.Project.Items.OfType<TextItem>().Single().Text, "words typed in the inspector");
        vm.UndoCommand.Execute(null);
        Assert.True(vm.Project.IsUnchanged, "adding and typing are one step");
    }

    [Test]
    public static void Place_moves_every_chosen_text()
    {
        var vm = Video();
        var a = TextAt(0.1, 0.1, 0.2, 0.1);
        var b = TextAt(0.6, 0.4, 0.3, 0.1);
        vm.Apply(vm.Project.With(a).With(b));
        vm.SelectRow(TimelineRow.Text);
        vm.PlaceCommand.Execute("bottom");
        var texts = vm.Project.Items.OfType<TextItem>().ToList();
        Assert.True(texts.All(t => Math.Abs(t.Box.Bottom - (1 - Kairos.Engine.Captions.Captions.BottomMargin)) < 1e-9), "standing on the bottom line");
        Assert.True(texts.All(t => Math.Abs(t.Box.X + t.Box.Width / 2 - 0.5) < 1e-9), "centred");
        Assert.Equal("bottom", vm.TextPlace, "shown");
        vm.PlaceCommand.Execute("top");
        Assert.Equal("top", vm.TextPlace, "and up again");
    }

    /// <summary>Esc leaves a mode first, then the choice, and never the editor (spec §2.2: Back leaves, asked when there are changes).</summary>
    [Test]
    public static void Escape_steps_back_one_thing_at_a_time()
    {
        var vm = Video();
        bool closed = false;
        vm.Closed += () => closed = true;
        var text = TextAt(0.1, 0.1, 0.2, 0.1);
        vm.Apply(vm.Project.With(text));
        vm.Select(text);
        vm.KeyCommand("Escape");
        Assert.True(vm.SelectedItems.Count == 0 && !closed && !vm.AskingDiscard, "first nothing chosen");
        vm.DrawCommand.Execute(null);
        vm.KeyCommand("Escape");
        Assert.True(vm.EditMode == EditMode.None && !vm.AskingDiscard, "out of the mode");
        // Spec §2.2: Esc never leaves the editor. With nothing left to step back from it is used and changes nothing.
        Assert.True(vm.KeyCommand("Escape") && !vm.AskingDiscard && !closed && vm.Project.Items.Count == 1, "Esc does not leave, nor ask to");
        var unchanged = Video();
        bool left = false;
        unchanged.Closed += () => left = true;
        unchanged.KeyCommand("Escape");
        Assert.True(!left, "not even with nothing changed");
        vm.CloseCommand.Execute(null);
        Assert.True(vm.AskingDiscard, "Back leaves: with changes it asks");
    }

    /// <summary>A shape (or blur box) dragged on the picture ends its mode and is chosen, its settings showing.</summary>
    [Test]
    public static void A_shape_made_is_chosen_and_its_mode_ends()
    {
        var vm = Video();
        vm.ShapesCommand.Execute(null);
        vm.ShapeColor = "#3DDC84"; // the next shape's colour
        var made = new ShapeItem(Guid.NewGuid(), 0, 5, vm.ShapeKind, new System.Windows.Point(0.1, 0.1), new System.Windows.Point(0.3, 0.3), vm.ShapeColor, vm.ShapeThickness);
        vm.AddMade(made);
        Assert.True(vm.EditMode == EditMode.None && vm.SelectedItem?.Id == made.Id && vm.IsShapePage, "chosen, the shapes mode over");
        vm.ShapeKind = ShapeKind.Ellipse;
        Assert.Equal(ShapeKind.Ellipse, ((ShapeItem)vm.Project.Items.Single()).Kind, "its settings change it");
    }

    /// <summary>The timeline's rows: the clip, then a row per kind of item, every one there from the start.</summary>
    [Test]
    public static void Layers_come_with_what_is_added_and_kinds_can_still_be_chosen()
    {
        var vm = Video();
        Assert.Equal(1, vm.Rows.Count, "only the video at first");
        var caption = TextAt(0.1, 0.8, 0.3, 0.1) with { Group = Guid.NewGuid() };
        var stroke = new StrokeItem(Guid.NewGuid(), 0, 5, [[new System.Windows.Point(0, 0), new System.Windows.Point(0.1, 0.1)]], "#FFFFFF", 0.01);
        vm.Apply(vm.Project.With(caption).With(stroke));
        Assert.Equal(3, vm.Rows.Count, "a layer for each thing added");
        Assert.True(EditorViewModel.RowOf(caption) == TimelineRow.Text && EditorViewModel.RowOf(stroke) == TimelineRow.Draw, "captions in the text row, lines in draw");
        vm.SelectRow(TimelineRow.Text);
        Assert.True(vm.IsRowChosen(TimelineRow.Text) && !vm.IsRowChosen(TimelineRow.Draw), "the text row is chosen");
    }

    static TextItem TextAt(double x, double y, double w, double h) =>
        new(Guid.NewGuid(), 0, 30, "GG", new System.Windows.Rect(x, y, w, h), "#FFFFFF", 0.06, TextEffect.Box);

    [Test]
    public static void Points_are_stored_independent_of_the_view_size()
    {
        // A 16:9 picture in a wide view (bars left and right) and in a tall one (bars top and bottom).
        var wide = EditGeometry.PictureRect(new System.Windows.Size(1000, 400), 16 / 9.0);
        var tall = EditGeometry.PictureRect(new System.Windows.Size(400, 1000), 16 / 9.0);
        Assert.Near(400 * 16 / 9.0, wide.Width, 1e-6, "fills the height");
        Assert.Near(400 * 9 / 16.0, tall.Height, 1e-6, "fills the width");
        var a = EditGeometry.Normalize(new System.Windows.Point(wide.X + wide.Width * 0.25, wide.Y + wide.Height * 0.5), wide);
        var b = EditGeometry.Normalize(new System.Windows.Point(tall.X + tall.Width * 0.25, tall.Y + tall.Height * 0.5), tall);
        Assert.True(Math.Abs(a.X - 0.25) < 1e-9 && Math.Abs(a.Y - 0.5) < 1e-9 && Math.Abs(b.X - a.X) < 1e-9 && Math.Abs(b.Y - a.Y) < 1e-9,
            $"same place on the picture: {a} {b}");
        var outside = EditGeometry.Normalize(new System.Windows.Point(-50, -50), wide);
        Assert.True(outside.X == 0 && outside.Y == 0, "kept on the picture");
    }

    [Test]
    public static void A_corner_drag_resizes_and_keeps_the_box_inside()
    {
        var box = new System.Windows.Rect(0.6, 0.6, 0.3, 0.3);
        var bigger = EditGeometry.Resize(box, Corner.BottomRight, new System.Windows.Point(1.3, 1.2));
        Assert.True(Math.Abs(bigger.Right - 1) < 1e-9 && Math.Abs(bigger.Bottom - 1) < 1e-9, $"stops at the edge: {bigger}");
        Assert.Near(0.6, bigger.X, 1e-9, "the opposite corner stays");
        var tiny = EditGeometry.Resize(box, Corner.TopLeft, new System.Windows.Point(0.95, 0.95));
        Assert.True(tiny.Width >= EditGeometry.MinSize - 1e-9 && tiny.Height >= EditGeometry.MinSize - 1e-9, $"never smaller than the minimum: {tiny}");
    }

    [Test]
    public static void Hit_test_picks_the_topmost_item()
    {
        var below = TextAt(0.1, 0.1, 0.4, 0.2);
        var above = TextAt(0.2, 0.15, 0.4, 0.2);
        Assert.Equal(above.Id, EditGeometry.HitTest([below, above], new System.Windows.Point(0.3, 0.2), 0.01)?.Id, "the one drawn last");
        Assert.Equal(below.Id, EditGeometry.HitTest([below, above], new System.Windows.Point(0.12, 0.12), 0.01)?.Id, "only the first there");
        Assert.Equal(null, EditGeometry.HitTest([below, above], new System.Windows.Point(0.9, 0.9), 0.01), "nothing");
    }

    /// <summary>A look's tile in the library puts it on a part whole, as the part's own tiles do (not at the last look's strength).</summary>
    [Test]
    public static void A_look_from_the_library_comes_in_whole()
    {
        var start = EditProject.For(@"C:\Clips\a.mp4", 30).WithParts([0], k => k with { Look = ColourLook.Warm, LookStrength = 0.3 });
        var vm = new EditorViewModel(start, isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3);
        vm.SelectPart(0);
        vm.LookHereCommand.Execute(ColourLook.Mono);
        Assert.True(vm.Project.Kept[0].Look == ColourLook.Mono && vm.Project.Kept[0].LookStrength == 1, $"Mono at {vm.Project.Kept[0].LookStrength}");
    }

    [Test]
    public static void A_new_item_lasts_five_seconds_from_the_playhead()
    {
        var p = EditProject.For("c.mp4", 30).SplitAt(10).SplitAt(20).DeleteSegmentAt(15); // keeps 0..10 and 20..30
        var (start, end) = EditGeometry.NewItemTime(p, 2);
        Assert.True(start == 2 && end == 7, $"2..7: {start}..{end}");
        (start, end) = EditGeometry.NewItemTime(p, 18); // edit time 18 = source 28
        Assert.True(Math.Abs(start - 28) < 1e-9 && Math.Abs(end - 30) < 1e-9, $"stops at the clip's end: {start}..{end}");
        var whole = EditProject.For("c.mp4", 30);
        (start, end) = EditGeometry.NewItemTime(whole, 30); // where playing stops
        Assert.True(start == 25 && end == 30, $"at the end: its last five seconds, {start}..{end}");
        (start, end) = EditGeometry.NewItemTime(whole.SplitAt(25).DeleteSegmentAt(27), 25); // keeps 0..25
        Assert.True(Math.Abs(start - 20) < 1e-9 && Math.Abs(end - 25) < 1e-9, $"the tail cut away: the five seconds before it, {start}..{end}");
        (start, end) = EditGeometry.NewItemTime(EditProject.For("b.png", 0), 0);
        Assert.True(start == 0 && end == 0, "a screenshot has no time");
    }

    [Test]
    public static void Item_bars_follow_the_edit()
    {
        var item = new TextItem(Guid.NewGuid(), 22, 24, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var p = EditProject.For("c.mp4", 30).SplitAt(5).SplitAt(20).DeleteSegmentAt(10).With(item); // keeps 0..5 and 20..30
        var bar = TimelineMath.ItemBars(p).Single();
        Assert.True(Math.Abs(bar.Start - 7) < 1e-9 && Math.Abs(bar.End - 9) < 1e-9, $"at 7..9 of the edit: {bar.Start}..{bar.End}");
        var gone = new TextItem(Guid.NewGuid(), 8, 12, "x", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        Assert.Equal(1, TimelineMath.ItemBars(p.With(gone)).Count, "an item that is all cut out has no bar");
    }

    [Test]
    public static void Dragging_a_bar_end_writes_source_time()
    {
        var item = new TextItem(Guid.NewGuid(), 22, 24, "GG", new System.Windows.Rect(0.1, 0.1, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        var p = EditProject.For("c.mp4", 30).SplitAt(5).SplitAt(20).DeleteSegmentAt(10).With(item);
        var longer = TimelineMath.WithBarEdge(p, item, start: false, output: 11);
        Assert.Near(26, longer.End, 1e-9, "edit time 11 is source 26");
        var earlier = TimelineMath.WithBarEdge(p, item, start: true, output: 3);
        Assert.Near(3, earlier.Start, 1e-9, "edit time 3 is source 3");
        var crossed = TimelineMath.WithBarEdge(p, item, start: true, output: 14);
        Assert.True(crossed.Start < crossed.End, "an end dragged past the other keeps the item at least a moment long");
    }

    [Test]
    public static void Playback_skips_the_cut()
    {
        var p = EditProject.For("c.mp4", 30).SplitAt(5).SplitAt(20).DeleteSegmentAt(10); // 0..5 and 20..30
        string Show(IEnumerable<PlayRange> r) => string.Join(", ", r.Select(x => $"{x.SourceStart:0.##}..{x.SourceEnd:0.##}@{x.OutputStart:0.##}x{x.Factor:0.##}"));
        Assert.Equal("0..5@0x1, 20..30@5x1", Show(EditorPlayback.Ranges(p, 0)), "from the start: both parts, the cut skipped");
        Assert.Equal("22..30@7x1", Show(EditorPlayback.Ranges(p, 7)), "from the playhead");
        var fast = EditProject.For("c.mp4", 30).SetSpeed(0, 10, 2);
        Assert.Equal("0..10@0x2, 10..30@5x1", Show(EditorPlayback.Ranges(fast, 0)), "a faster part plays at its speed");
    }

    [Test]
    public static void A_look_changes_the_preview_picture()
    {
        TestFfmpeg.Load();
        var p = EditProject.For("c.mp4", 30) with { Look = ColourLook.Mono };
        var px = new byte[32 * 18 * 4];
        for (int i = 0; i < px.Length; i += 4)
            (px[i], px[i + 1], px[i + 2], px[i + 3]) = ((byte)30, (byte)40, (byte)220, (byte)255);
        using (var colour = new FrameFilter(32, 18, ColourLooks.Filter(p.Look, p.LookStrength)))
            EditorPlayback.Filter(p, colour, px, 32, 18, source: 1);
        Assert.True(Math.Abs(px[2] - px[1]) < 12 && Math.Abs(px[1] - px[0]) < 12, $"grey: {px[2]},{px[1]},{px[0]}");
    }

    /// <summary>What the preview plays, as "tracks gains" (0 is the mix).</summary>
    static string Heard(SoundLevels s, ClipSpan part, TrackLayout layout)
    {
        var plan = EditorPlayback.PreviewSound(s, part, layout);
        return $"{string.Join("+", plan.Tracks)} {string.Join("+", plan.Gains.Select(g => g.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)))}";
    }

    static readonly TrackLayout TwoTracks = TrackLayout.Of([], 3), OneTrack = TrackLayout.Of([], 1),
        FiveTracks = TrackLayout.Of(["Mix", "Game", "Discord", "Microphone", "Other sounds"], 5);

    [Test]
    public static void The_preview_plays_the_sound_left_on()
    {
        Assert.Equal("1+2 1+1", Heard(new SoundLevels(), Plain, TwoTracks), "game and mic, as recorded");
        Assert.Equal("1+2 0.5+0", Heard(Sounds.Clip(game: 0.5, micMuted: true), Plain, TwoTracks), "the game alone");
        Assert.Equal("1+2 0+0.8", Heard(Sounds.Clip(mic: 0.8, gameMuted: true), Plain, TwoTracks), "the mic alone");
        Assert.Equal("1+2 0+0", Heard(Sounds.Clip(gameMuted: true, micMuted: true), Plain, TwoTracks), "nothing");
        Assert.Equal("0 0.3", Heard(new SoundLevels(All: 0.3), Plain, OneTrack), "a one-track clip: its sound");
        // A part's own levels on top of the clip's.
        Assert.Equal("1+2 1.5+1", Heard(new SoundLevels(), Plain with { Levels = Sounds.Part(game: 1.5) }, TwoTracks), "a louder part");
        Assert.Equal("1+2 0.75+0", Heard(Sounds.Clip(game: 0.5), Plain with { Levels = Sounds.Part(game: 1.5, mic: 0) }, TwoTracks), "the part's mic off");
        Assert.Equal("0 0.6", Heard(new SoundLevels(All: 0.3), Plain with { Levels = Sounds.Part(game: 2) }, OneTrack), "a one-track part");
    }

    [Test]
    public static void The_preview_mixes_the_clips_own_tracks()
    {
        var discordOff = new SoundLevels { Tracks = default(TrackLevels).WithMuted(1, true).With(2, 0.5) };
        Assert.Equal("1+2+3+4 1+0+0.5+1", Heard(discordOff, Plain, FiveTracks), "Discord muted, the mic at half, the others as recorded");
        Assert.Equal("1+2+3+4 1+0+1.5+1", Heard(discordOff, Plain with { Levels = default(TrackLevels).With(2, 3) }, FiveTracks),
            "a part's own level on top");
    }

    static string JobFolder(out string original)
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-jobs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        original = Path.Combine(dir, "Game 2026-10-16 18-00-00.mp4");
        File.WriteAllText(original, "original");
        return dir;
    }

    static string Write(string path, string text)
    {
        File.WriteAllText(path, text);
        return path;
    }

    [Test]
    public static void A_new_copy_sits_beside_the_original()
    {
        Text.Language = "en";
        string dir = JobFolder(out string original);
        try
        {
            var jobs = new EditJobs((_, part, _, _) => Write(part, "edited"), _ => throw new Exception("nothing is recycled"));
            var job = jobs.Start(EditProject.For(original, 30), replaceOriginal: false);
            string? saved = job.Task.GetAwaiter().GetResult();
            Assert.Equal(Path.Combine(dir, "Game 2026-10-16 18-00-00 (edited).mp4"), saved, "beside it, named as edited");
            Assert.Equal("original", File.ReadAllText(original), "the original is kept");
            Assert.Equal(2, Directory.GetFiles(dir).Length, "no part file left");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void Replace_recycles_the_original_only_after_success()
    {
        string dir = JobFolder(out string original);
        try
        {
            bool recycled = false;
            var jobs = new EditJobs((_, part, _, _) =>
            {
                File.WriteAllText(part, "half");
                throw new Kairos.Engine.Share.ShareException("the encoder failed", "share.err.encoder");
            }, _ => recycled = true);
            string? failed = null;
            var job = jobs.Start(EditProject.For(original, 30), replaceOriginal: true);
            job.Failed += why => failed = why;
            Assert.Equal(null, job.Task.GetAwaiter().GetResult(), "nothing saved");
            Assert.True(!recycled && File.ReadAllText(original) == "original", "the original stays");
            Assert.Equal(1, Directory.GetFiles(dir).Length, "the half-written file is gone");
            string why = Kairos.App.Text.Get("share.err.encoder");
            Assert.True(failed == why || job.Error == why, $"and it says why in the user's words: {failed ?? job.Error}");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void Closing_cancels_and_cleans()
    {
        string dir = JobFolder(out string original);
        try
        {
            using var started = new ManualResetEventSlim();
            var jobs = new EditJobs((_, part, _, ct) =>
            {
                File.WriteAllText(part, "half");
                started.Set();
                ct.WaitHandle.WaitOne(5000);
                ct.ThrowIfCancellationRequested();
                return part;
            }, _ => { });
            var job = jobs.Start(EditProject.For(original, 30), replaceOriginal: false);
            started.Wait(5000);
            jobs.CancelAll();
            Assert.Equal(null, job.Task.GetAwaiter().GetResult(), "cancelled");
            Assert.Equal(1, Directory.GetFiles(dir).Length, "only the original is left");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// The window closing mid-save: the process waits (briefly) for the save to stop and remove its part file, instead of
    /// ending with it half written in the clip folder.
    /// </summary>
    [Test]
    public static void Closing_the_window_mid_save_waits_for_the_part_file_to_go()
    {
        string dir = JobFolder(out string original);
        try
        {
            using var started = new ManualResetEventSlim();
            var jobs = new EditJobs((_, part, _, ct) =>
            {
                File.WriteAllText(part, "half");
                started.Set();
                ct.WaitHandle.WaitOne(5000);
                Thread.Sleep(300); // an export takes a moment to stop
                ct.ThrowIfCancellationRequested();
                return part;
            }, _ => { });
            jobs.Start(EditProject.For(original, 30), replaceOriginal: false);
            started.Wait(5000);
            Assert.True(jobs.CancelAndWait(TimeSpan.FromSeconds(5)), "stopped in time");
            Assert.Equal(1, Directory.GetFiles(dir).Length, "only the original is left, before the process ends");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void Leftovers_of_an_interrupted_save_are_swept()
    {
        string dir = JobFolder(out string original);
        try
        {
            string game = Directory.CreateDirectory(Path.Combine(dir, "Game")).FullName;
            string id = Guid.NewGuid().ToString("N"), id2 = Guid.NewGuid().ToString("N");
            string[] leftovers =
            [
                Path.Combine(dir, $".Game 2026-10-16 18-00-00.{id}.edit.mp4"),
                Path.Combine(game, $".Clip.{id}.edit.mp4.{id2}.part"),
                Path.Combine(game, $".Shot.{id}.edit.png"),
            ];
            string[] kept = [Path.Combine(dir, ".hidden.txt"), Path.Combine(game, "Clip (edited).mp4"), Path.Combine(game, ".Clip.edit.mp4")];
            foreach (string f in leftovers.Concat(kept))
                File.WriteAllText(f, "x");
            EditJobs.SweepLeftovers(dir);
            Assert.True(leftovers.All(f => !File.Exists(f)), "half-written saves removed");
            Assert.True(kept.All(File.Exists) && File.Exists(original), "everything else stays");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void Replace_keeps_the_edit_when_the_camera_file_will_not_go()
    {
        string dir = JobFolder(out string original);
        try
        {
            string camera = Kairos.Engine.ClipLibrary.CameraOf(original);
            File.WriteAllText(camera, "camera");
            var jobs = new EditJobs((_, part, _, _) => Write(part, "edited"), path =>
            {
                if (path == camera)
                    throw new IOException("the Recycle Bin refused it");
                File.Delete(path);
            });
            string? saved = jobs.Start(EditProject.For(original, 30), replaceOriginal: true).Task.GetAwaiter().GetResult();
            Assert.Equal(original, saved, "saved in the original's place");
            Assert.Equal("edited", File.ReadAllText(original), "the edit is there, not thrown away");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>The edit saved in place of the original: the original's marks go (they were its moments), another clip's stay.</summary>
    [Test]
    public static void Replace_drops_the_originals_marks()
    {
        string dir = JobFolder(out string original);
        try
        {
            var marks = new ClipMarks(ClipMarks.DefaultPath); // the test run's own data folder
            string other = Path.Combine(dir, "Alex other.mp4");
            marks.Add(original, [3, 12]);
            marks.Add(other, [5]);
            var jobs = new EditJobs((_, part, _, _) => Write(part, "edited"), File.Delete);
            jobs.Start(EditProject.For(original, 30), replaceOriginal: true).Task.GetAwaiter().GetResult();
            Assert.Equal(0, marks.For(original).Count, "the edit has none of the original's");
            Assert.Equal(1, marks.For(other).Count, "another clip keeps its own");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public static void Replace_keeps_the_edit_as_a_copy_when_the_name_cannot_be_taken()
    {
        string dir = JobFolder(out string original);
        try
        {
            var jobs = new EditJobs((_, part, _, _) => Write(part, "edited"), path =>
            {
                File.Delete(path);
                Directory.CreateDirectory(path); // the name taken the moment it was free
            });
            string? saved = jobs.Start(EditProject.For(original, 30), replaceOriginal: true).Task.GetAwaiter().GetResult();
            Assert.True(saved != null && saved != original && File.ReadAllText(saved) == "edited", $"the edit is kept beside it: {saved}");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// The original could not go to the Recycle Bin (a player holds it, or "delete for good?" was answered No): the edit
    /// is kept as a new copy beside it, never thrown away with the minutes it took.
    /// </summary>
    [Test]
    public static void Replace_keeps_the_edit_as_a_copy_when_the_original_cannot_be_recycled()
    {
        foreach (Exception refusal in new Exception[] { new IOException("in use"), new OperationCanceledException("the user kept the file") })
        {
            string dir = JobFolder(out string original);
            try
            {
                var jobs = new EditJobs((_, part, _, _) => Write(part, "edited"), _ => throw refusal);
                string? saved = jobs.Start(EditProject.For(original, 30), replaceOriginal: true).Task.GetAwaiter().GetResult();
                Assert.True(saved != null && saved != original && File.ReadAllText(saved) == "edited", $"{refusal.GetType().Name}: the edit is kept beside it: {saved}");
                Assert.True(File.Exists(original), $"{refusal.GetType().Name}: the original stays");
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Test]
    public static void Replace_releases_the_file_first()
    {
        string dir = JobFolder(out string original);
        try
        {
            var order = new List<string>();
            var jobs = new EditJobs((_, part, _, _) => { order.Add("render"); return Write(part, "edited"); },
                path => { order.Add("recycle"); File.Delete(path); });
            var job = jobs.Start(EditProject.For(original, 30), replaceOriginal: true, releaseSource: () => order.Add("release"));
            string? saved = job.Task.GetAwaiter().GetResult();
            Assert.Equal("render, release, recycle", string.Join(", ", order), "players let go of it before it is recycled");
            Assert.Equal(original, saved, "the edit takes the original's name");
            Assert.Equal("edited", File.ReadAllText(original), "and is the edit");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// A new text, then a press on the inspector's words field: the text stays and the field keeps the keyboard (the
    /// editor took it back and dropped the empty text, so what was typed went to its shortcuts). Left empty there, it goes.
    /// </summary>
    [Test]
    public static void Typing_a_new_texts_words_in_the_inspector_keeps_the_text() => OnSta(() =>
    {
        var vm = Video();
        var canvas = new EditCanvas(vm);
        canvas.Measure(new System.Windows.Size(640, 360));
        canvas.Arrange(new System.Windows.Rect(0, 0, 640, 360));
        void Pump() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        vm.AddTextCommand.Execute(null);
        Pump();
        Assert.True(canvas.Typing, "typing opens on the picture");
        canvas.CloseEditor(movedOn: true); // the keyboard went to another field: the inspector's words
        Assert.Equal(1, vm.Project.Items.Count, "the new text stays while its words are typed in the inspector");
        vm.DropEmptyTexts();
        Assert.Equal(1, vm.Project.Items.Count, "still chosen, it stays when its words box lets go");
        vm.ClearChoice();
        Assert.Equal(0, vm.Project.Items.Count, "let go without words, it goes");
        vm.AddTextCommand.Execute(null);
        Pump();
        canvas.CloseEditor();
        Assert.Equal(0, vm.Project.Items.Count, "typing ended anywhere else: an empty text goes at once, as before");
    });

    /// <summary>
    /// Simple's Text tile, then a style before any words: the keyboard goes to the style tile, and the text stays chosen,
    /// its sheet open, and takes the style. Let go with no words, it goes (review D2-1).
    /// </summary>
    [Test]
    public static void A_new_text_takes_a_style_before_its_words() => OnSta(() =>
    {
        var vm = Video();
        vm.EditorLayout = EditorLook.Simple;
        var canvas = new EditCanvas(vm);
        Shot(canvas, 640, 360);
        void Pump() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        vm.OpenToolCommand.Execute(SimpleTool.Text);
        Pump();
        var editor = canvas.Children.OfType<System.Windows.Controls.TextBox>().Single();
        editor.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, 0, editor,
            new System.Windows.Controls.RadioButton()) { RoutedEvent = System.Windows.Input.Keyboard.LostKeyboardFocusEvent });
        Pump();
        vm.TextEffect = TextEffect.Pill;
        var text = vm.Project.Items.OfType<TextItem>().SingleOrDefault();
        Assert.True(text is { Effect: TextEffect.Pill }, "the new text is still there and takes the style");
        Assert.True(vm.SelectedItem?.Id == text!.Id && vm.SimpleTool == SimpleTool.Text, "still chosen, its sheet open");
        vm.ClearChoice();
        Assert.Equal(0, vm.Project.Items.Count, "let go with no words, it goes");
    });

    /// <summary>Typing ended on purpose (Enter, Esc, a press elsewhere on the picture, another mode): an empty new text goes at once.</summary>
    [Test]
    public static void Ending_the_typing_drops_an_empty_text_at_once() => OnSta(() =>
    {
        using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("keys") { WindowStyle = 0 }); // never shown
        void Pump() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        void Key(EditCanvas canvas, System.Windows.Input.Key key) => canvas.Children.OfType<System.Windows.Controls.TextBox>().Single().RaiseEvent(
            new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
        foreach (var (how, end) in new (string, Action<EditorViewModel, EditCanvas>)[]
                 {
                     ("Enter", (_, canvas) => Key(canvas, System.Windows.Input.Key.Enter)),
                     ("Esc", (_, canvas) => Key(canvas, System.Windows.Input.Key.Escape)),
                     ("a press elsewhere on the picture", (_, canvas) => canvas.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0,
                         System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.UIElement.MouseLeftButtonDownEvent })),
                     ("another mode", (vm, _) => vm.EditMode = EditMode.Draw),
                 })
        {
            var vm = Video();
            var canvas = new EditCanvas(vm);
            Shot(canvas, 640, 360);
            vm.AddTextCommand.Execute(null);
            Pump();
            Assert.True(canvas.Typing, how + ": typing opens on the picture");
            end(vm, canvas);
            Pump();
            Assert.Equal(0, vm.Project.Items.Count, how + ": the empty text goes at once");
        }
    });

    /// <summary>A text added while a new one is still empty and chosen (the Text tool pressed twice): that one goes, the new one is chosen (review N1).</summary>
    [Test]
    public static void A_text_added_over_an_empty_one_is_chosen()
    {
        var vm = Video();
        vm.AddTextCommand.Execute(null);
        vm.AddTextCommand.Execute(null);
        var texts = vm.Project.Items.OfType<TextItem>().ToList();
        Assert.True(texts.Count == 1 && vm.SelectedItem?.Id == texts[0].Id, $"one text, chosen ({texts.Count} texts, {vm.SelectedItems.Count} chosen)");
    }

    /// <summary>An empty text shows nothing: Back asks nothing about it, and Save leaves it out.</summary>
    [Test]
    public static void Back_and_save_leave_out_an_empty_text()
    {
        var vm = Video();
        bool closed = false;
        vm.Closed += () => closed = true;
        vm.AddTextCommand.Execute(null); // chosen, no words
        vm.CloseCommand.Execute(null);
        Assert.True(closed && !vm.AskingDiscard && vm.Project.Items.Count == 0, "Back: no change to keep, the editor closes");

        var saving = Video();
        int asked = 0;
        saving.SaveAsked += () => asked++;
        saving.Brightness = 0.2;
        saving.AddTextCommand.Execute(null);
        saving.TextEffect = TextEffect.Box; // an empty box would still draw its background
        saving.PrimaryCommand.Execute(null);
        Assert.True(asked == 1 && !saving.Project.Items.OfType<TextItem>().Any(), "Save: the edit is saved without it");
    }

    [Test]
    public static void Two_drags_of_one_slider_are_two_undo_steps()
    {
        var vm = Video();
        vm.Brightness = 0.2;
        vm.Brightness = 0.3; // one drag: one step
        vm.EndAmend();
        vm.Brightness = 0.6;
        vm.UndoCommand.Execute(null);
        Assert.True(Math.Abs(vm.Brightness - 0.3) < 1e-9, "the first undo takes back the second drag only");
        vm.UndoCommand.Execute(null);
        Assert.True(Math.Abs(vm.Brightness) < 1e-9, "the second the first drag");
    }

    [Test]
    public static void A_parts_edge_drag_is_one_undo_step()
    {
        var vm = Video();
        vm.Apply(vm.Project.SplitAt(10));
        var original = vm.Project;
        vm.SelectPart(0);
        vm.Amend("part-edge:0", TimelineMath.WithPartEdge(original, 0, start: false, -1));
        vm.Amend("part-edge:0", TimelineMath.WithPartEdge(original, 0, start: false, -2));
        vm.EndAmend();
        vm.Amend("part-edge:0", TimelineMath.WithPartEdge(vm.Project, 0, start: false, -1));
        vm.UndoCommand.Execute(null);
        Assert.Near(8, vm.Project.Kept[0].End, 1e-9, "the second drag is a step of its own");
        vm.UndoCommand.Execute(null);
        Assert.True(ReferenceEquals(original, vm.Project), "one undo takes back the whole first drag");
    }

    [Test]
    public static void Letting_go_of_a_slider_ends_its_step() => OnSta(() =>
    {
        int ended = 0;
        var slider = new System.Windows.Controls.Slider();
        var thumb = new System.Windows.Controls.Primitives.Thumb();
        var root = new System.Windows.Controls.Grid { Children = { slider, thumb } };
        EditorView.EndStepsOnRelease(root, () => ended++);
        thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0, 0, false));
        Assert.Equal(1, ended, "a thumb let go");
        slider.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = System.Windows.UIElement.PreviewMouseUpEvent });
        Assert.Equal(2, ended, "a mouse button let go");
        using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("keys") { WindowStyle = 0 }); // never shown
        System.Windows.Input.KeyEventArgs Up(System.Windows.UIElement on)
        {
            var e = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Right)
                { RoutedEvent = System.Windows.UIElement.PreviewKeyUpEvent };
            on.RaiseEvent(e);
            return e;
        }
        Up(slider);
        Assert.Equal(3, ended, "an arrow key let go on a slider");
        Up(thumb);
        Assert.Equal(3, ended, "a key let go elsewhere ends nothing (typing goes on in its step)");
    });

    [Test]
    public static void A_click_into_the_words_keeps_a_new_text_one_undo_step() => OnSta(() =>
    {
        var vm = Video();
        var words = new System.Windows.Controls.TextBox();
        var root = new System.Windows.Controls.Grid { Children = { words } };
        EditorView.EndStepsOnRelease(root, vm.EndAmend);
        vm.AddTextCommand.Execute(null);
        words.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = System.Windows.UIElement.PreviewMouseUpEvent });
        vm.Words = "GG";
        Assert.Equal("GG", vm.Project.Items.OfType<TextItem>().Single().Text, "the text is in the edit with its words");
        vm.UndoCommand.Execute(null);
        Assert.Equal(0, vm.Project.Items.Count, "one undo takes back the text and its words together");
    });

    [Test]
    public static void A_long_replay_zooms_to_about_eight_pixels_a_frame()
    {
        static EditorViewModel Of(double seconds, double fps) =>
            new(EditProject.For(@"C:\Clips\a.mp4", seconds), isPicture: false, EditorMode.Library, 16 / 9.0, 3, sourceFps: fps);
        Assert.Near(960, Of(1200, 60).MaxZoom, 1e-9, "20 minutes at 60 fps");
        Assert.Near(24, Of(30, 60).MaxZoom, 1e-9, "30 s");
        Assert.Near(20, Picture().MaxZoom, 1e-9, "a screenshot: at least 20");
        var vm = Of(1200, 60);
        vm.TimelineZoom = 5000;
        Assert.Near(960, vm.TimelineZoom, 1e-9, "never closer than that");
    }

    [Test]
    public static void The_zoom_slider_moves_by_the_same_factor_all_along()
    {
        var vm = new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 1200), isPicture: false, EditorMode.Library, 16 / 9.0, 3, sourceFps: 60);
        vm.TimelineZoomStep = 0;
        Assert.Near(1, vm.TimelineZoom, 1e-9, "the start: the whole clip");
        vm.TimelineZoomStep = 1;
        Assert.Near(vm.MaxZoom, vm.TimelineZoom, 1e-6, "the end: the closest");
        vm.TimelineZoomStep = 0.5;
        Assert.Near(Math.Sqrt(vm.MaxZoom), vm.TimelineZoom, 1e-6, "halfway: the same factor each way");
        vm.TimelineZoom = 1;
        Assert.Near(0, vm.TimelineZoomStep, 1e-9, "and back");
    }

    /// <summary>A clip with one sound track shows it in a band along the video row's bottom; nothing else changes.</summary>
    [Test]
    public static void A_one_track_clip_shows_its_sound_under_its_pictures() => OnSta(() =>
    {
        var vm = Video(audioStreams: 1);
        var timeline = new EditTimeline(vm);
        var plain = Pixels(Shot(timeline, 900, 220));
        timeline.MixPeaks = [.. Enumerable.Repeat(0.9f, 30 * Kairos.Engine.Edit.WavePeaks.PerSecond)];
        var waved = Pixels(Shot(timeline, 900, 220));
        var box = new TimelineLayout(vm.Project, vm.Rows, 900, viewHeight: 220, videoRow: timeline.VideoRow).PartBoxes()[0];
        int Changed(double top, double bottom)
        {
            int count = 0;
            for (int y = (int)Math.Ceiling(top); y < (int)bottom; y++)
                for (int x = (int)box.Left + 8; x < (int)box.Right - 8; x++)
                    if (plain[(y * 900 + x) * 4] != waved[(y * 900 + x) * 4])
                        count++;
            return count;
        }
        Assert.True(Changed(box.Bottom - 11, box.Bottom - 1) > box.Width, "the band along the bottom shows the sound");
        Assert.Equal(0, Changed(0, box.Bottom - 13), "the rest is as it was");
    });

    [Test]
    public static void A_backwards_parts_wave_runs_backwards()
    {
        var box = new System.Windows.Rect(100, 0, 200, 40);
        Assert.Near(12.5, EditTimeline.SourceAt(new ClipSpan(10, 20), box, 150), 1e-9, "forward: a quarter in");
        Assert.Near(20, EditTimeline.SourceAt(new ClipSpan(10, 20) { Reversed = true }, box, 100), 1e-9, "backwards: starts at its end");
        Assert.Near(10, EditTimeline.SourceAt(new ClipSpan(10, 20) { Reversed = true }, box, 300), 1e-9, "and ends at its start");
    }

    /// <summary>
    /// A backwards part shown from memory looks once a screen refresh but makes each picture once (it cloned, filtered
    /// and made a new picture on every tick, the same picture again and again).
    /// </summary>
    [Test]
    public static void A_backwards_part_makes_each_picture_once() => OnSta(() =>
    {
        var vm = Video();
        vm.Apply(vm.Project with { Kept = [new ClipSpan(0, 0.3) { Reversed = true }, new ClipSpan(0.3, 30)] });
        var session = new FakeSession();
        int shown = 0;
        using var playback = new EditorPlayback(vm, _ => shown++, _ => { }, session);
        playback.ShowFromMemory(0, [(0, new byte[16]), (0.1, new byte[16]), (0.2, new byte[16])], 2, 2);
        var frame = new System.Windows.Threading.DispatcherFrame();
        // Until the next part starts (a busy PC took longer than a fixed 600 ms), at most 3 s.
        var limit = System.Diagnostics.Stopwatch.StartNew();
        var stop = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        stop.Tick += (_, _) =>
        {
            if (session.Starts.Count == 0 && limit.ElapsedMilliseconds < 3000)
                return;
            stop.Stop();
            frame.Continue = false;
        };
        stop.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        Assert.True(playback.MemoryPicturesMade is >= 2 and <= 3, $"each of its pictures made once ({playback.MemoryPicturesMade})");
        Assert.Equal(playback.MemoryPicturesMade, shown, "and shown once");
        Assert.True(session.Starts.Count == 1 && session.Starts[0] >= 0.3 - 1e-9, "then the next part plays on");
    });

    /// <summary>A still part after a playing one is read while that one plays (it was read only when reached: a stop).</summary>
    [Test]
    public static void A_frozen_part_is_read_while_the_part_before_it_plays() => OnSta(() =>
    {
        var vm = Video();
        vm.Apply(vm.Project.FreezeAt(10, 2, 0.05));
        Assert.True(vm.Project.Kept.Count == 3 && vm.Project.Kept[1].Hold > 0, "a still part after the first");
        var session = new FakeSession();
        using var playback = new EditorPlayback(vm, _ => { }, _ => { }, session);
        vm.KeyCommand("Space");
        session.Positions[0](7.9);
        Assert.Equal(0, playback.MemoryReadsStarted, "more than 2 s left: not read yet");
        session.Positions[0](8.5);
        Assert.Equal(1, playback.MemoryReadsStarted, "1.5 s before the cut, the still part is read");
        session.Positions[0](9.5);
        session.End();
        Assert.Equal(1, playback.MemoryReadsStarted, "reached, it is not read again");
    });

    [Test]
    public static void A_backwards_part_on_the_card_keeps_the_clips_rate_within_its_budget()
    {
        const long frame = 1920 * 1080 * 4;
        Assert.Near(1 / 60.0, EditorPlayback.BackwardStep(1, frame, 60), 1e-12, "a short part: every picture of a 60 fps clip");
        Assert.Near(1 / 24.0, EditorPlayback.BackwardStep(1, frame, 0), 1e-12, "the rate not known: 24 a second");
        Assert.Near(1 / 24.0, EditorPlayback.BackwardStep(1, frame, 15), 1e-12, "never fewer than 24 a second");
        Assert.Near(20 * frame / 1e9, EditorPlayback.BackwardStep(20, frame, 60), 1e-12, "a long part: as many as a gigabyte holds");
    }

    [Test]
    public static void The_new_keys_have_names()
    {
        static string? Name(System.Windows.Input.ModifierKeys m, System.Windows.Input.Key k) => EditorView.KeyName(m, k, slider: false);
        var ctrl = System.Windows.Input.ModifierKeys.Control;
        var none = System.Windows.Input.ModifierKeys.None;
        Assert.Equal("Ctrl+Shift+Z", Name(ctrl | System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.Z), "redo the other way");
        Assert.Equal("Ctrl+Z", Name(ctrl, System.Windows.Input.Key.Z), "undo stays");
        Assert.Equal("Ctrl+S", Name(ctrl, System.Windows.Input.Key.S), "export");
        Assert.Equal("S", Name(none, System.Windows.Input.Key.S), "split stays");
        Assert.Equal("J,K,L", string.Join(",", new[] { System.Windows.Input.Key.J, System.Windows.Input.Key.K, System.Windows.Input.Key.L }.Select(k => Name(none, k))), "J, K and L");
        Assert.True(EditorView.KeyName(none, System.Windows.Input.Key.Left, slider: true) is null, "a focused slider keeps its arrows");
        Assert.True(Name(none, System.Windows.Input.Key.F9) is null && Name(none, System.Windows.Input.Key.F10) is null, "no key of OBS's");
    }

    [Test]
    public static void Ctrl_S_opens_the_export_only_with_changes()
    {
        var vm = Video();
        int asked = 0;
        vm.SaveAsked += () => asked++;
        Assert.True(vm.KeyCommand("Ctrl+S"), "taken");
        Assert.Equal(0, asked, "nothing changed: nothing to save");
        vm.Apply(vm.Project.SplitAt(10));
        vm.KeyCommand("Ctrl+S");
        Assert.Equal(1, asked, "with a change, like the Export button");
    }

    [Test]
    public static void K_pauses_and_L_plays() => OnSta(() =>
    {
        var vm = Video();
        var asked = new List<bool>();
        vm.PlayRequested += asked.Add;
        vm.KeyCommand("L");
        vm.KeyCommand("K");
        Assert.Equal("True,False", string.Join(",", asked), "L plays, K pauses");

        var session = new FakeSession();
        using var playback = new EditorPlayback(vm, _ => { }, _ => { }, session);
        vm.KeyCommand("L");
        Assert.True(session.Playing && session.Starts.Count == 1, "L plays");
        vm.KeyCommand("L");
        Assert.True(session.Playing && session.Starts.Count == 1, "L again: plays on, not started over");
        vm.KeyCommand("K");
        Assert.True(!session.Playing, "K pauses");
        vm.KeyCommand("K");
        Assert.True(!session.Playing && session.Starts.Count == 1, "K again: stays paused");

        vm.PlayheadOutput = 10;
        vm.KeyCommand("J");
        Assert.Near(9, vm.PlayheadOutput, 1e-9, "J: a second back, as the left arrow goes");
    });

    [Test]
    public static void Ctrl_Shift_Z_redoes()
    {
        var vm = Video();
        vm.Apply(vm.Project.SplitAt(10));
        vm.KeyCommand("Ctrl+Z");
        Assert.Equal(1, vm.Project.Kept.Count, "undone");
        vm.KeyCommand("Ctrl+Shift+Z");
        Assert.Equal(2, vm.Project.Kept.Count, "done again");
    }

    // ---------------------------------------------------------------- markers

    static string Marks(EditorViewModel vm) => Marks(vm.Project.Markers);

    static string Marks(IEnumerable<double> markers) => string.Join(",", markers.Select(m => m.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));

    static System.Windows.Point Middle(System.Windows.Rect box) => new(box.Left + box.Width / 2, box.Top + box.Height / 2);

    /// <summary>M (and the tool row's button) puts a marker at the playhead, on the clip's own time; where one is already, nothing.</summary>
    [Test]
    public static void M_adds_a_marker_at_the_playhead_once()
    {
        var vm = Video();
        vm.PlayheadOutput = 4;
        Assert.True(vm.KeyCommand("M"), "M is taken");
        Assert.Equal("4", Marks(vm), "a marker at the playhead");
        vm.KeyCommand("M");
        vm.AddMarkerCommand.Execute(null);
        Assert.Equal("4", Marks(vm), "the same place again: nothing added");
        Assert.True(vm.Project.IsUnchanged && !vm.PrimaryCommand.CanExecute(null), "a marker changes nothing in the clip: there is nothing to export");
        vm.PlayheadOutput = 9;
        vm.AddMarkerCommand.Execute(null);
        Assert.Equal("4,9", Marks(vm), "the tool row's button adds one too");
        vm.UndoCommand.Execute(null);
        Assert.Equal("4", Marks(vm), "one marker is one step to undo");

        // On the clip's time: its first two seconds play twice as fast, so the edit's fifth second is the clip's sixth.
        vm.Apply(vm.Project.SplitAt(2).WithParts([0], k => k with { Speed = 2 }));
        vm.PlayheadOutput = 5;
        vm.KeyCommand("M");
        Assert.Equal("4,6", Marks(vm), "a marker is on the clip's own time, kept in order");

        Assert.Equal("M", EditorView.KeyName(System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.M, slider: false), "the window sends M");
        Assert.True(EditorView.KeyName(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.M, slider: false) is null, "and M alone");

        // What M did before stays: with one of the clip's sound tracks chosen it mutes that track.
        vm.ChooseTrack(0, 3);
        Assert.True(vm.KeyCommand("M") && vm.ChosenTrackMuted, "a chosen sound track: M mutes it");
        Assert.Equal("4,6", Marks(vm), "and adds no marker");

        var simple = Video();
        simple.EditorLayout = EditorLook.Simple;
        simple.PlayheadOutput = 4;
        Assert.True(!simple.KeyCommand("M") && !simple.AddMarkerCommand.CanExecute(null) && simple.Project.Markers.Count == 0, "Simple has no markers");
        Assert.True(!Picture().KeyCommand("M"), "a picture has no time to mark");
    }

    /// <summary>
    /// A marker is a small flag at the top of the ruler. Pressed, the playhead goes to it and it is the chosen one; dragged,
    /// it moves in time (one step to undo, snapping as bars do); Delete removes the chosen one. It never lies on a ruler
    /// time's digits, and the playhead's time is drawn over it.
    /// </summary>
    [Test]
    public static void A_press_on_a_flag_moves_the_playhead() => OnSta(() =>
    {
        var vm = Video();
        var text = TextBetween(14, 18);
        vm.Apply(vm.Project.With(text) with { Markers = [5, 12] });
        var timeline = new EditTimeline(vm);
        Shot(timeline, 1100, 320);
        var layout = timeline.Layout();
        var flags = timeline.Flags(layout);
        Assert.Equal("5,12", Marks(flags.Select(f => f.Marker)), "a flag for each marker");
        Assert.True(flags.All(f => f.Box is { Width: >= 10 and <= 12, Height: >= 6 and <= 7 } && f.Box.Top >= 0 && f.Box.Bottom < TimelineLayout.RulerHeight
            && Math.Abs(Middle(f.Box).X - layout.XOf(f.Marker)) < 1e-6), "small, on the ruler, each at its time");

        timeline.Press(Middle(flags[1].Box));
        timeline.Release();
        Assert.Near(12, vm.PlayheadOutput, 1e-6, "pressed: the playhead goes to it");
        Assert.True(vm.ChosenMarker == 12 && Marks(vm) == "5,12", "it is the chosen one, and a press moves nothing");

        timeline.Press(Middle(flags[1].Box));
        timeline.Drag(new System.Windows.Point(layout.XOf(22.3), 3));
        timeline.Drag(new System.Windows.Point(layout.XOf(22), 3));
        timeline.Release();
        Assert.Equal("5,22", Marks(vm), "dragged: the flag moves in time");
        Assert.True(vm.ChosenMarker is { } moved && Math.Abs(moved - 22) < 1e-6 && Math.Abs(vm.PlayheadOutput - 22) < 1e-6, "still the chosen one, the playhead on it");
        vm.UndoCommand.Execute(null);
        Assert.Equal("5,12", Marks(vm), "one drag is one step to undo");

        timeline.Press(Middle(timeline.Flags(layout)[1].Box));
        timeline.Drag(new System.Windows.Point(layout.XOf(13.9), 3));
        timeline.Release();
        Assert.Equal("5,14", Marks(vm), "near a bar's end it snaps to it, as bars do");

        timeline.Press(Middle(timeline.Flags(layout)[0].Box));
        timeline.Release();
        Assert.True(vm.DeleteCommand.CanExecute(null) && vm.KeyCommand("Delete"), "Delete is taken");
        Assert.Equal("14", Marks(vm), "the chosen flag goes");
        Assert.True(vm.ChosenMarker == null && vm.Project.Items.Count == 1, "and nothing else");
        vm.KeyCommand("Delete");
        Assert.Equal("14", Marks(vm), "no flag chosen: Delete leaves the markers alone");

        timeline.Press(Middle(timeline.Flags(layout)[0].Box));
        timeline.Release();
        vm.Select(text);
        Assert.True(vm.ChosenMarker == null, "choosing a bar lets the flag go");
        vm.KeyCommand("Delete");
        Assert.True(vm.Project.Items.Count == 0 && Marks(vm) == "14", "Delete then removes the bar, not the flag");
        Assert.Equal(0, new EditTimeline(vm) { Shape = TimelineShape.Simple }.Flags(layout).Count, "Simple's timeline draws no flags");

        // A flag right over one of the ruler's times: it changes no pixel of the time's digits.
        var bare = Video();
        bare.PlayheadOutput = 20;
        var plain = new EditTimeline(bare);
        var before = Pixels(Shot(plain, 1100, 320));
        var label = plain.RulerLabels[1];
        double over = plain.Layout().OutputAt(label.Left + label.Width / 2);
        var marked = Video();
        marked.PlayheadOutput = 20;
        marked.Apply(marked.Project with { Markers = [over] });
        var flagged = new EditTimeline(marked);
        var after = Pixels(Shot(flagged, 1100, 320));
        var flag = flagged.Flags(flagged.Layout()).Single().Box;
        int changed = 0, onDigits = 0;
        for (int y = 0; y < (int)TimelineLayout.RulerHeight; y++)
            for (int x = (int)flag.Left - 2; x <= (int)flag.Right + 2; x++)
            {
                int was = BitConverter.ToInt32(before, (y * 1100 + x) * 4), now = BitConverter.ToInt32(after, (y * 1100 + x) * 4);
                if (now != was)
                {
                    changed++;
                    if (was != 0)
                        onDigits++;
                }
            }
        Assert.True(changed > 0, "the flag shows");
        Assert.Equal(0, onDigits, "it lies on no pixel of the ruler's time");

        // The playhead on the flag: the playhead's time is drawn over it, whole.
        bare.PlayheadOutput = over;
        marked.PlayheadOutput = over;
        before = Pixels(Shot(plain, 1100, 320));
        after = Pixels(Shot(flagged, 1100, 320));
        var bubble = flagged.HeadTimeBox;
        Assert.True(bubble.Left < flag.Left && bubble.Right > flag.Right, "the playhead's time is over the flag");
        int through = 0;
        for (int y = (int)bubble.Top; y < (int)bubble.Bottom; y++)
            for (int x = (int)bubble.Left; x < (int)bubble.Right; x++)
                if (BitConverter.ToInt32(before, (y * 1100 + x) * 4) != BitConverter.ToInt32(after, (y * 1100 + x) * 4))
                    through++;
        Assert.Equal(0, through, "no pixel of the playhead's time is the flag's");
        Assert.True(flagged.FlagMarkBox == null, "a flag that is not the chosen one has no mark under the playhead's time");

        // The chosen flag under the playhead's time (as right after a press on it): its mark hangs under that time, so it is still seen.
        flagged.Press(Middle(flag));
        flagged.Release();
        var chosen = Pixels(Shot(flagged, 1100, 320));
        bubble = flagged.HeadTimeBox;
        Assert.True(marked.ChosenMarker == over && bubble.Left < flag.Left && bubble.Right > flag.Right, "pressed: chosen, the playhead's time over it");
        Assert.True(flagged.FlagMarkBox is { Width: >= 10 } mark && mark.Top >= bubble.Bottom - 0.5 && Math.Abs(Middle(mark).X - Middle(flag).X) < 0.5,
            $"its mark under the playhead's time, where the flag is: {flagged.FlagMarkBox}");
        var under = flagged.FlagMarkBox!.Value;
        marked.ClearMarker();
        var letGo = Pixels(Shot(flagged, 1100, 320));
        Assert.True(flagged.FlagMarkBox == null, "let go: no mark");
        int seen = 0;
        for (int y = (int)under.Top; y < (int)Math.Ceiling(under.Bottom); y++)
            for (int x = (int)under.Left; x < (int)Math.Ceiling(under.Right); x++)
                if (BitConverter.ToInt32(chosen, (y * 1100 + x) * 4) != BitConverter.ToInt32(letGo, (y * 1100 + x) * 4))
                    seen++;
        Assert.True(seen >= 20, $"the mark shows: {seen} pixels of it");
        flagged.Press(Middle(flag));
        flagged.Release();
        marked.PlayheadOutput = over > 15 ? over - 10 : over + 10;
        Shot(flagged, 1100, 320);
        Assert.True(marked.ChosenMarker == over && flagged.FlagMarkBox == null, "the playhead's time off the chosen flag: the flag itself shows, no mark");
    });

    /// <summary>A dragged bar's end meets a marker as it meets a cut or another bar; with Snap off, or in Simple (no flags), it does not.</summary>
    [Test]
    public static void Bars_snap_to_markers() => OnSta(() =>
    {
        var text = TextBetween(2, 6);
        double EndAfterDrag(bool snap = true, TimelineShape shape = TimelineShape.Layers)
        {
            var vm = Video();
            vm.Apply(vm.Project.With(text) with { Markers = [10] });
            vm.Snap = snap;
            var timeline = new EditTimeline(vm) { Shape = shape };
            Shot(timeline, 1100, 320);
            var layout = timeline.Layout();
            int row = Enumerable.Range(0, layout.Rows.Count).First(r => layout.Rows[r].Items.Contains(text.Id));
            var from = Middle(layout.Bars(row).First(b => b.Bar.Item.Id == text.Id).Box);
            timeline.Press(from);
            timeline.Drag(new System.Windows.Point(from.X + layout.XOf(3.9) - layout.XOf(0), from.Y));
            timeline.Release();
            return vm.Project.Items.Single().End;
        }
        Assert.Near(10, EndAfterDrag(), 1e-6, "let go a little before the marker: its end meets it");
        Assert.Near(9.9, EndAfterDrag(snap: false), 0.02, "Snap off: it stays where it was let go");
        Assert.Near(9.9, EndAfterDrag(shape: TimelineShape.Simple), 0.02, "Simple shows no flags and snaps to none");

        // Where the marker plays in the edit: cut and sped up, it is a mark there; in a cut-away part it is none.
        var p = EditProject.For("a.mp4", 30).SplitAt(4).WithParts([0], k => k with { Speed = 2 }) with { Markers = [10] };
        Assert.True(TimelineMath.SnapMarks(p, [], 0).Any(m => Math.Abs(m - 8) < 1e-9), "the clip's tenth second plays at the edit's eighth: the mark is there");
        var cut = EditProject.For("a.mp4", 30).SplitAt(8).SplitAt(12).WithoutParts([1]) with { Markers = [10] };
        Assert.Equal("0,8,26", Marks(TimelineMath.SnapMarks(cut, [], 0).Distinct().Order()), "a marker in a cut-away part is no mark: the ends and the cut only");
    });

    /// <summary>The recorder's marks of the clip are its markers when the editor opens it; a draft gone on with has its own.</summary>
    [Test]
    public static void The_recorders_marks_arrive_as_markers()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-marker-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string clip = Path.Combine(dir, "a.mp4"), other = Path.Combine(dir, "b.mp4"), drafts = Path.Combine(dir, "Drafts");
            File.WriteAllBytes(clip, new byte[1000]);
            var marks = new ClipMarks(Path.Combine(dir, "marks.txt"));
            marks.Add(clip, [40, 12.5, 75]);
            EditorViewModel Open() => new(EditProject.For(clip, 60).WithMarks(marks.For(clip)), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3) { DraftFolder = drafts };

            var vm = Open();
            vm.LookForDraft();
            Assert.Equal("12.5,40", Marks(vm), "the recorder's marks inside the clip, in order (one past its end is left out)");
            Assert.True(!vm.HasDraft && vm.Project.IsUnchanged && !vm.UndoCommand.CanExecute(null), "they are there as it opens: nothing changed, nothing to undo");
            Assert.Equal(0, EditProject.For(other, 60).WithMarks(marks.For(other)).Markers.Count, "a clip the recorder marked nothing in has none");

            // The recorder's own marks alone are nothing to keep: no draft is written for them.
            bool Drafted() => Directory.Exists(drafts) && Directory.GetFiles(drafts, "*.json").Length > 0;
            vm.SaveDraft();
            Assert.True(!Drafted(), "the recorder's marks alone leave no draft");

            // One put by hand on the untouched clip is no edit of the clip, but it is kept: drafted, and back at the next open.
            vm.PlayheadOutput = 20;
            vm.KeyCommand("M");
            Assert.True(vm.Project.IsUnchanged && !vm.PrimaryCommand.CanExecute(null), "a marker is no edit of the clip: nothing to save");
            vm.FlushDraft(); // closed (Back does not ask: the clip is unchanged)
            Assert.True(Drafted(), "markers put by hand are drafted");
            var back = Open();
            back.LookForDraft();
            Assert.True(back.HasDraft, "and offered at the next open");
            back.ContinueDraftCommand.Execute(null);
            Assert.True(Marks(back) == "12.5,20,40" && back.Project.IsUnchanged, $"they come back: {Marks(back)}");
            back.UndoCommand.Execute(null);
            back.SaveDraft();
            Assert.True(!Drafted(), "taken back to the markers it opened with: nothing to keep");

            // Put down while a draft waits, then that draft dropped: the marker is still kept.
            vm.SaveDraft();
            var third = Open();
            third.LookForDraft();
            third.PlayheadOutput = 50;
            third.KeyCommand("M");
            third.DropDraftCommand.Execute(null);
            third.FlushDraft();
            Assert.Equal("12.5,40,50", Marks(EditDraft.Load(drafts, clip, 60)?.Markers ?? []), "Start over, with a marker put down meanwhile: that marker is drafted");

            // With an edit they are kept in its draft: the user's own, not the recorder's again.
            vm.Apply(vm.Project.SplitAt(30) with { Markers = [5] });
            vm.SaveDraft();
            var again = Open();
            again.LookForDraft();
            Assert.True(again.HasDraft, "the draft is offered");
            again.PlayheadOutput = 20;
            again.KeyCommand("M");
            again.FlushDraft();
            Assert.True(again.HasDraft && EditDraft.Load(drafts, clip, 60) != null, "a marker put down while the draft waits is no edit: the offer and the draft stay");
            again.ContinueDraftCommand.Execute(null);
            Assert.Equal("5", Marks(again), "gone on with: the draft's own markers");

            vm.ResetCommand.Execute(null);
            vm.ConfirmResetCommand.Execute(null);
            Assert.True(vm.Project.IsUnchanged && Marks(vm) == "5", "Reset takes the edits back and leaves the markers");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>A marker whose moment is cut away has no flag; it stays in the edit and shows again when its part is back.</summary>
    [Test]
    public static void A_marker_in_a_cut_away_part_is_not_drawn_and_comes_back_with_the_part() => OnSta(() =>
    {
        var vm = Video();
        vm.Apply(vm.Project.SplitAt(10).SplitAt(20) with { Markers = [4, 12, 25] });
        var timeline = new EditTimeline(vm);
        Shot(timeline, 1100, 320);
        string Drawn() => Marks(timeline.Flags(timeline.Layout()).Select(f => f.Marker));
        Assert.Equal("4,12,25", Drawn(), "a flag for each");
        vm.Apply(vm.Project.WithoutParts([1]));
        Assert.Equal("4,12,25", Marks(vm), "the middle cut away: its marker stays in the edit");
        Assert.Equal("4,25", Drawn(), "but has no flag");
        var layout = timeline.Layout();
        Assert.Near(layout.XOf(15), Middle(timeline.Flags(layout)[1].Box).X, 1e-6, "the one after the cut is where its moment now plays");

        vm.UndoCommand.Execute(null);
        Assert.Equal("4,12,25", Drawn(), "the part back: its flag with it");
        vm.Apply(vm.Project.WithoutParts([1]));
        vm.Apply(TimelineMath.WithPartEdge(vm.Project, 0, start: false, deltaOutput: 5));
        Assert.Equal("4,12,25", Drawn(), "the part before dragged out over the marker's moment: the flag is back");
    });

    /// <summary>The export page's card as EditorView.xaml writes it.</summary>
    static string ExportCardXaml()
    {
        string xaml = File.ReadAllText(EditorLayoutTests.SourceFile("Ui", "Edit", "EditorView.xaml"));
        int from = xaml.IndexOf("<Border", xaml.IndexOf("x:Name=\"SaveChoice\"", StringComparison.Ordinal), StringComparison.Ordinal);
        return xaml[from..(xaml.LastIndexOf("</Border>", StringComparison.Ordinal) + "</Border>".Length)];
    }

    /// <summary>
    /// That card made from a model, in the language now set, with the app's look and the window's font (its presses taken out:
    /// no window is behind it), laid out with all the height it asks for.
    /// </summary>
    static System.Windows.Controls.Border ExportCard(EditorViewModel vm)
    {
        string card = System.Text.RegularExpressions.Regex.Replace(ExportCardXaml(), " (Click|MouseLeftButtonDown)=\"\\w+\"", "");
        var host = (System.Windows.Controls.Grid)System.Windows.Markup.XamlReader.Parse(
            "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\""
            + " xmlns:l=\"clr-namespace:Kairos.Ui;assembly=Kairos\" xmlns:e=\"clr-namespace:Kairos.Ui.Edit;assembly=Kairos\">"
            + "<Grid.Resources><ResourceDictionary><ResourceDictionary.MergedDictionaries><e:EditorSections/></ResourceDictionary.MergedDictionaries></ResourceDictionary></Grid.Resources>"
            + card + "</Grid>");
        host.DataContext = vm;
        host.FlowDirection = Text.IsRightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        System.Windows.Documents.TextElement.SetFontFamily(host, UiFonts.Build(Text.IsArabic)!);
        System.Windows.Documents.TextElement.SetFontSize(host, 13);
        host.Measure(new System.Windows.Size(1024, double.PositiveInfinity));
        host.Arrange(new System.Windows.Rect(host.DesiredSize));
        host.UpdateLayout();
        return (System.Windows.Controls.Border)host.Children[0];
    }

    /// <summary>Neither it nor anything it is in is collapsed.</summary>
    internal static bool Shown(System.Windows.FrameworkElement element)
    {
        for (System.Windows.DependencyObject? at = element; at != null; at = System.Windows.Media.VisualTreeHelper.GetParent(at))
            if (at is System.Windows.UIElement { Visibility: not System.Windows.Visibility.Visible })
                return false;
        return true;
    }

    /// <summary>
    /// The export page with its quality and cover rows: whole on every screen the editor has sizes for, in every language, with
    /// no scrolling and nothing folded away; the two rows are Advanced's, and a GIF has neither.
    /// </summary>
    [Test]
    public static void The_export_page_fits_at_every_size_with_the_new_rows() => OnSta(() =>
    {
        SectionStackTests.Theme();
        string xaml = ExportCardXaml();
        Assert.True(!xaml.Contains("Scroll", StringComparison.Ordinal) && !xaml.Contains("Expander", StringComparison.Ordinal), "the page neither scrolls nor folds a part away");
        var sizes = new[] { (W: 1600, H: 900), (W: 1280, H: 720), (W: 1024, H: 600) }; // the editor's size levels, down to its floor
        var off = new List<string>();
        foreach (string language in new[] { "en", "ar", "de", "es", "fr", "pt-BR", "ru", "zh-Hans", "it" })
            LanguageTests.WithLanguage(language, () =>
            {
                // The fullest page: ten minutes for 20 MB (its warning shows), an original that can be replaced.
                var vm = new EditorViewModel(EditProject.For("a.mp4", 600), false, EditorMode.Library, 16.0 / 9, 1, null, null, 1920, 60) { EditorLayout = EditorLook.Advanced };
                vm.PrepareExport();
                vm.ExportMb = 20;
                vm.ExportQualityLevel = (int)ExportQuality.Custom; // its rate's row shows too
                Assert.True(vm.ExportTooLong && vm.ExportCanReplace && vm.ShowsExportMore && vm.ShowsExportCustom, "the fullest page");
                var card = ExportCard(vm);
                T Named<T>(string key) where T : System.Windows.FrameworkElement =>
                    SectionStackTests.Under<T>(card).Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == Text.Get(key));
                System.Windows.Controls.TextBlock Label(string key) => SectionStackTests.Under<System.Windows.Controls.TextBlock>(card).First(t => t.Text == Text.Get(key));
                var quality = Named<System.Windows.Controls.ComboBox>("nav.quality");
                var cover = Named<System.Windows.Controls.CheckBox>("export.cover");
                var rate = Named<System.Windows.Controls.Slider>("export.quality.custom");
                Assert.True(Shown(quality) && Shown(cover) && Shown(rate), language + ": Advanced shows the quality, Custom's rate and the cover");
                Assert.Equal(5, quality.Items.Count, language + ": as recorded, the three steps and Custom");
                foreach (var (w, h) in sizes)
                    if (card.DesiredSize.Height > h || card.DesiredSize.Width > w)
                        off.Add($"{language} at {w}x{h}: the card asks {card.DesiredSize.Width:0}x{card.DesiredSize.Height:0}");
                foreach (var control in new System.Windows.FrameworkElement[] { quality, rate, cover, Label("nav.quality"), Label("export.cover") })
                {
                    double left = control.TranslatePoint(new System.Windows.Point(0, 0), card).X, right = control.TranslatePoint(new System.Windows.Point(control.ActualWidth, 0), card).X;
                    if (Math.Min(left, right) < 24 - 0.5 || Math.Max(left, right) > 600 - 24 + 0.5)
                        off.Add($"{language}: {control.GetType().Name} from {left:0} to {right:0} leaves the card's 24..576");
                }
                if (Label("nav.quality").ActualHeight > Label("export.size").ActualHeight + 0.5 || Label("export.cover").ActualHeight > Label("export.replace").ActualHeight + 0.5)
                    off.Add($"{language}: a new row's name takes a second line");
                double full = card.DesiredSize.Height; // kept: the card follows the model, and the next layout pass is its too
                Console.WriteLine($"EXPORT PAGE {language}: {card.DesiredSize.Width:0}x{full:0} at its fullest");

                // What the page asks for, and that it opens afresh as its other choices do.
                vm.ExportMbps = 12;
                Assert.True(vm.ExportChoice is { Quality: ExportQuality.Custom, Mbps: 12 } && vm.ExportMbpsLabel == "12 Mbps", language + ": Custom carries its rate");
                vm.ExportQualityLevel = (int)ExportQuality.Small;
                Assert.True(vm.ExportChoice.Mbps == 0 && !vm.ShowsExportCustom, language + ": another level, no rate of its own");
                vm.ExportWithCover = true;
                vm.PlayheadOutput = 12;
                Assert.True(vm.ExportChoice is { Quality: ExportQuality.Small, Cover: true, CoverAt: 12 }, language + ": the choice carries the quality, the cover and the playhead");
                vm.ExportIsGif = true;
                Assert.True(!vm.ShowsExportMore && vm.ExportChoice is { Quality: ExportQuality.AsRecorded, Cover: false }, language + ": a GIF has neither");
                vm.ExportIsH264 = true;
                vm.EditorLayout = EditorLook.Simple;
                Assert.True(!vm.ShowsExportMore && vm.ExportChoice is { Quality: ExportQuality.AsRecorded, Cover: false }, language + ": Simple has neither, whatever Advanced chose");
                var simple = ExportCard(vm);
                bool qualityRow = Shown(SectionStackTests.Under<System.Windows.Controls.ComboBox>(simple).Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == Text.Get("nav.quality")));
                bool coverRow = Shown(SectionStackTests.Under<System.Windows.Controls.CheckBox>(simple).Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == Text.Get("export.cover")));
                Assert.True(!qualityRow && !coverRow && simple.DesiredSize.Height < full,
                    $"{language}: Simple's page is as it was, without the two rows (quality {qualityRow}, cover {coverRow}, the card {simple.DesiredSize.Height:0} of {full:0})");
                vm.EditorLayout = EditorLook.Advanced;
                vm.PrepareExport();
                Assert.True(vm.ExportQualityLevel == 0 && !vm.ExportWithCover, language + ": the page opens as recorded with no cover, as its other choices open");
            });
        Assert.True(off.Count == 0, "the export page does not fit: " + string.Join("; ", off));
    });

    /// <summary>
    /// What only Advanced can set (keys, a blend, a mask, a removed colour) and what only Advanced makes (an effect, a video
    /// over the picture) is an ordinary chip in Simple with the "edited in Advanced" mark at its end, named when the mouse is
    /// on the chip; Advanced's bars have no such mark. Moved in Simple, it keeps every one of those settings (spec 5.9).
    /// </summary>
    [Test]
    public static void An_item_edited_in_advanced_wears_its_badge_in_simple_and_keeps_its_settings_through_a_move() => OnSta(() =>
    {
        Text.Language = "en";
        var box = new System.Windows.Rect(0.1, 0.1, 0.3, 0.2);
        var plain = new ImageItem(Guid.NewGuid(), 1, 4, @"C:\Clips\logo.png", box);
        var text = new TextItem(Guid.NewGuid(), 5, 8, "GG", box, "#FFFFFF", 0.06, TextEffect.Box);
        EditItem[] edited =
        [
            text.WithKey(new PoseKey(0.5, KeyProp.Scale, 1.4)),
            text with { Id = Guid.NewGuid(), Start = 9, End = 12, Blend = Blend.Screen },
            plain with { Id = Guid.NewGuid(), Start = 13, End = 16, Mask = MaskKind.Circle, MaskFeather = 0.2 },
            plain with { Id = Guid.NewGuid(), Start = 17, End = 20, Key = new ColourKey("#00FF00") },
            new EffectItem(Guid.NewGuid(), 21, 24, EffectKind.Glitch, 0.7),
            new VideoItem(Guid.NewGuid(), 25, 28, @"C:\Clips\over.mp4", 0, box),
        ];
        var vm = new EditorViewModel(edited.Aggregate(EditProject.For(@"C:\Clips\a.mp4", 30).With(plain), (p, item) => p.With(item)),
            isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3) { EditorLayout = EditorLook.Simple };
        var timeline = new EditTimeline(vm) { Shape = TimelineShape.Simple };
        byte[] pixels = Pixels(Shot(timeline, 1400, 300));
        System.Windows.Rect Chip(Guid id)
        {
            var layout = timeline.Layout();
            return Enumerable.Range(0, layout.Rows.Count).SelectMany(layout.Bars).Single(b => b.Bar.Item.Id == id).Box;
        }
        int Light(double x, double y) => pixels[((int)y * 1400 + (int)x) * 4] + pixels[((int)y * 1400 + (int)x) * 4 + 1] + pixels[((int)y * 1400 + (int)x) * 4 + 2];
        string word = Text.Get("editor.editedInAdvanced");
        Assert.True(word is { Length: > 0 and <= 40 } && word != "editor.editedInAdvanced", "the mark has its words");

        var plainChip = Chip(plain.Id);
        Assert.True(timeline.AdvancedMark(plain, plainChip) == null, "a thing Simple could have made: no mark");
        timeline.Drag(new System.Windows.Point(plainChip.Left + plainChip.Width / 2, plainChip.Top + plainChip.Height / 2));
        Assert.True(timeline.ToolTip == null, "and nothing said under the mouse");
        foreach (var item in edited)
        {
            string what = item.GetType().Name + (item.Keys.Count > 0 ? " with keys" : item.Blend != Blend.Normal ? " blended" : item is ImageItem { Mask: not MaskKind.None } ? " masked" : "");
            var chip = Chip(item.Id);
            Assert.True(timeline.AdvancedMark(item, chip) is { } mark && mark.Left >= chip.Left + chip.Width / 2 && mark.Right <= chip.Right && mark.Top >= chip.Top && mark.Bottom <= chip.Bottom,
                $"{what}: its mark at the chip's end, inside it");
            var at = timeline.AdvancedMark(item, chip)!.Value;
            int badge = Light(at.Left + 1.5, at.Top + at.Height / 2), beside = Light(at.Left - 3, at.Top + at.Height / 2);
            Assert.True(badge < beside - 30, $"{what}: the mark is drawn, a dark label on the chip ({badge} against {beside} beside it)");
            timeline.Drag(new System.Windows.Point(chip.Left + chip.Width / 4, chip.Top + chip.Height / 2));
            Assert.Equal(word, timeline.ToolTip as string, $"{what}: the mouse on the chip says why");
            Assert.True(timeline.AdvancedMark(item, new System.Windows.Rect(chip.Left, chip.Top, 30, chip.Height)) == null, $"{what}: a chip too short for it keeps its icon alone");
        }
        var advanced = new EditTimeline(vm) { Shape = TimelineShape.Layers };
        Shot(advanced, 1400, 400);
        Assert.True(edited.All(item => advanced.AdvancedMark(item, new System.Windows.Rect(100, 100, 200, 24)) == null), "Advanced's bars have no such mark");

        // Moved in Simple: a new time, the same settings.
        static string Settings(EditItem item) => $"{item.GetType().Name} keys [{string.Join("; ", item.Keys)}] scale {item.Scale} turn {item.Rotation} opacity {item.Opacity} blend {item.Blend} " + item switch
        {
            ImageItem image => $"mask {image.Mask} {image.MaskFeather} key {image.Key}",
            VideoItem video => $"mask {video.Mask} {video.MaskFeather} key {video.Key} file {video.File} from {video.From} level {video.Level}",
            EffectItem effect => $"{effect.Kind} {effect.Strength} {effect.Speed}",
            _ => "",
        };
        foreach (var item in edited)
        {
            var chip = Chip(item.Id);
            var from = new System.Windows.Point(chip.Left + chip.Width / 2, chip.Top + chip.Height / 2);
            timeline.Press(from);
            timeline.Drag(new System.Windows.Point(from.X - 40, from.Y));
            timeline.Release();
            var moved = vm.Project.Items.Single(i => i.Id == item.Id);
            Assert.True(moved.Start < item.Start - 0.3 && Math.Abs(moved.End - moved.Start - (item.End - item.Start)) < 1e-6, $"{item.GetType().Name}: moved in Simple ({item.Start} to {moved.Start})");
            Assert.Equal(Settings(item), Settings(moved), "its Advanced settings after the move");
            Shot(timeline, 1400, 300);
            Assert.True(timeline.AdvancedMark(moved, Chip(item.Id)) != null, $"{item.GetType().Name}: still marked");
        }
    });

    /// <summary>
    /// An edit made with Simple alone has no tracks. Opened in Advanced (as its draft keeps it) every thing is on a track of
    /// its family, a row of the timeline, and what was over what on the picture still is; the first track gesture writes
    /// those tracks into the edit and changes nothing on the picture or in the saved clip's graph.
    /// </summary>
    [Test]
    public static void An_edit_made_in_simple_opens_in_advanced_on_tracks_in_the_same_order() => OnSta(() =>
    {
        Text.Language = "en";
        var simple = Video();
        simple.EditorLayout = EditorLook.Simple;
        // As Simple's tiles make them, all at the same time so each lies over the one before: a text, a blur box, a line, a
        // second text, an arrow, then a sound.
        simple.PlayheadOutput = 2;
        simple.OpenToolCommand.Execute(SimpleTool.Text);
        simple.Words = "One";
        simple.CloseSheet();
        simple.AddMade(new BlurItem(Guid.NewGuid(), 2, 6, new System.Windows.Rect(0.2, 0.2, 0.2, 0.2)));
        simple.AddStroke([new System.Windows.Point(0.1, 0.1), new System.Windows.Point(0.3, 0.3)]);
        simple.ClearChoice();
        simple.OpenToolCommand.Execute(SimpleTool.Text);
        simple.Words = "Two";
        simple.CloseSheet();
        simple.AddMade(new ShapeItem(Guid.NewGuid(), 2, 6, ShapeKind.Arrow, new System.Windows.Point(0.2, 0.2), new System.Windows.Point(0.4, 0.4), "#FFFFFF", 0.01));
        simple.Apply(simple.Project.With(new SoundItem(Guid.NewGuid(), 1, 9, @"C:\Music\song.mp3")));
        var made = simple.Project;
        Assert.True(made.Items.Count == 6 && !made.Tracked && made.Items.All(i => i.Track == Guid.Empty), $"made in Simple: six things, no tracks ({made.Items.Count})");
        static List<Guid> Picture(EditProject p) => [.. Tracks.InDrawOrder(p).Where(i => i is not (BlurItem or SoundItem)).Select(i => i.Id)];
        var order = Picture(made);
        Assert.Equal(4, order.Count, "four things drawn over the picture");

        var kept = System.Text.Json.JsonSerializer.Deserialize<EditProject>(System.Text.Json.JsonSerializer.Serialize(made, EditDraft.Options), EditDraft.Options)! with { Source = made.Source };
        var vm = new EditorViewModel(kept, isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 3) { EditorLayout = EditorLook.Advanced };
        var tracked = vm.TrackedProject;
        foreach (var item in tracked.Items)
            Assert.True(tracked.Tracks.SingleOrDefault(t => t.Id == item.Track) is { } track && track.Family == Tracks.FamilyOf(item), $"{item.GetType().Name}: on a track of its family");
        Assert.True(order.SequenceEqual(Picture(tracked)), "the same order on the picture");
        Assert.True(!vm.Project.Tracked, "the edit itself is as Simple left it until a track is touched");

        var timeline = new EditTimeline(vm) { Shape = TimelineShape.Layers };
        Shot(timeline, 1400, 500);
        var layout = timeline.Layout();
        var rows = Enumerable.Range(0, layout.Rows.Count).SelectMany(row => layout.Bars(row).Select(b => (Row: row, b.Bar.Item.Id))).ToList();
        Assert.True(kept.Items.All(i => rows.Count(r => r.Id == i.Id) == 1), "every thing is one bar on a row");
        var down = rows.Where(r => order.Contains(r.Id)).OrderBy(r => r.Row).Select(r => r.Id).ToList();
        Assert.True(down.SequenceEqual(Enumerable.Reverse(order)), "the rows from the top are the picture from the top");

        // The first track gesture (a lock, and off again) writes the tracks into the edit: the picture and the saved clip are the same.
        var first = tracked.Tracks.First(t => t.Family == TrackFamily.Text);
        vm.ToggleTrackLockedCommand.Execute(first.Id);
        vm.ToggleTrackLockedCommand.Execute(first.Id);
        Assert.True(vm.Project.Tracked && order.SequenceEqual(Picture(vm.Project)), "with its tracks written: the same order on the picture");
    });
}
