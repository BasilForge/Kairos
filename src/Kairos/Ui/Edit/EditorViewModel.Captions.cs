using System.Windows;
using System.Windows.Input;
using Kairos.App;
using Kairos.Engine.Captions;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- auto captions

    readonly ICaptionMaker? _captions;
    CancellationTokenSource? _captionsRun;
    bool _showingIntro, _captionsBusy;
    double _captionsProgress;
    string _captionsStatus = "";

    /// <summary>A clip with sound (pictures have nothing to hear).</summary>
    public bool CanCaption => _captions != null && !IsPicture && HasSound;
    /// <summary>The explainer's button downloads first when something the chosen language needs is not on this PC.</summary>
    public bool NeedsDownload => _captions is { } captions && !captions.Ready(CaptionLanguage);
    public string IntroButton => Text.Get(NeedsDownload ? "editor.captions.download" : "editor.captions.start");

    bool _askingRecaption;

    /// <summary>Captions are there already: "make them again?" is showing (the new ones would take their place).</summary>
    public bool AskingRecaption { get => _askingRecaption; private set { _askingRecaption = value; Raise(); } }

    public ICommand RecaptionCommand { get; }
    public ICommand KeepCaptionsCommand { get; }

    /// <summary>The explainer is showing: what it does, and "download it?" when the model is not on this PC.</summary>
    public bool ShowingIntro
    {
        get => _showingIntro;
        private set
        {
            _showingIntro = value;
            Raise();
            Raise(nameof(NeedsDownload));
            Raise(nameof(IntroButton));
            Raise(nameof(CaptionsMade));
            Raise(nameof(AsksToStart));
            RefreshSources();
        }
    }

    /// <summary>Captions are in the edit, shown or turned off: the panel is where their tracks are turned off and on.</summary>
    public bool CaptionsMade => Project.Items.Concat(Project.OffCaptions).Any(i => i is TextItem { Group: not null });

    /// <summary>Making them again was agreed, and something has to be downloaded first.</summary>
    bool _remaking;

    /// <summary>The panel's button starts a run: nothing is made yet, or making them again was agreed (else: Done, Make again).</summary>
    public bool AsksToStart => !CaptionsMade || _remaking;

    /// <summary>The panel's "Done" with captions made: it closes.</summary>
    public ICommand CaptionsDoneCommand => NotNowCommand;

    ICommand? _makeAgain;

    /// <summary>The panel's "Make again": asked about first.</summary>
    public ICommand MakeAgainCommand => _makeAgain ??= new RelayCommand(_ =>
    {
        ShowingIntro = false;
        AskingRecaption = true;
    });
    public string DownloadQuestion => Text.Format("editor.captions.ask", Math.Max(1, (_captions?.DownloadBytes(CaptionLanguage) ?? 0) / (1024 * 1024)));

    public bool CaptionsBusy
    {
        get => _captionsBusy;
        private set
        {
            _captionsBusy = value;
            Raise();
            RaiseCaptionsButton();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>The Captions button shows (not working and nothing to tell)…</summary>
    public bool ShowsCaptionsButton => CanCaption && !_captionsBusy && _captionsStatus.Length == 0;
    /// <summary>…or how it went, in its place for a moment (<see cref="DismissCaptionsNote"/>).</summary>
    public bool HasCaptionsNote => !_captionsBusy && _captionsStatus.Length > 0;

    void RaiseCaptionsButton()
    {
        Raise(nameof(ShowsCaptionsButton));
        Raise(nameof(HasCaptionsNote));
    }

    /// <summary>0..1 while downloading or listening.</summary>
    public double CaptionsProgress { get => _captionsProgress; private set { _captionsProgress = value; Raise(); } }

    /// <summary>What it is doing, or how it went (empty: nothing to say).</summary>
    public string CaptionsStatus
    {
        get => _captionsStatus;
        private set
        {
            _captionsStatus = value;
            Raise();
            RaiseCaptionsButton();
        }
    }

    /// <summary>The button comes back.</summary>
    public void DismissCaptionsNote()
    {
        if (!_captionsBusy)
            CaptionsStatus = "";
    }

    /// <summary>The last run (tests wait on it).</summary>
    public Task CaptionsTask { get; private set; } = Task.CompletedTask;

    public ICommand CaptionsCommand { get; }
    public ICommand IntroStartCommand { get; }
    public ICommand NotNowCommand { get; }
    public ICommand CancelCaptionsCommand { get; }

    /// <summary>Stops a download or a listen (the editor closing, or Cancel).</summary>
    public void CancelCaptions()
    {
        ShowingIntro = false;
        _captionsRun?.Cancel();
    }

    // ---------------------------------------------------------------- the tracks captions hear

    /// <summary>What the first run will hear, where the user changed it (a track's key; the rest as <see cref="CaptionSource.On"/>).</summary>
    readonly Dictionary<string, bool> _sourceChoice = [];
    IReadOnlyList<CaptionSourceChip>? _captionSources;
    ICommand? _toggleSource;

    /// <summary>The clip's sound tracks captions can hear, each with its lines.</summary>
    public IReadOnlyList<CaptionSourceChip> CaptionSources => _captionSources ??=
    [
        .. Captions.Sources(Layout).Select(s => new CaptionSourceChip(this, s)),
        // The game's lines taken for its own characters: a chip of their own, after the tracks'.
        .. Captions.Sources(Layout).Where(s => s.Role == Engine.Audio.TrackRole.Game).Take(1).Select(s => new CaptionSourceChip(this, s, characters: true)),
    ];

    /// <summary>
    /// Before anything was heard: the run will hear it. After: it was heard and its lines are not turned off (a track not
    /// heard yet is off).
    /// </summary>
    internal bool SourceOn(string key, bool unasked) => Project.HeardSources.Count == 0
        ? _sourceChoice.GetValueOrDefault(key, unasked)
        : Project.HeardSources.Contains(key) && !Project.OffCaptions.Any(line => line.Source == key);

    /// <summary>
    /// A chip pressed (its parameter): <see cref="ToggleSource"/>. A track not heard yet cannot be listened to while
    /// something has to be downloaded: only the button that names the download's size starts one.
    /// </summary>
    public ICommand ToggleSourceCommand => _toggleSource ??= new RelayCommand(chip => ToggleSource((CaptionSourceChip)chip!),
        chip => !CaptionsBusy && (chip is not CaptionSourceChip one || Project.HeardSources.Count == 0 || one.Heard || !NeedsDownload));

    void RefreshSources()
    {
        foreach (var chip in _captionSources ?? [])
            chip.Refresh();
    }

    /// <summary>The last listen to one track alone (tests wait on it).</summary>
    public Task SourceTask { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Before the first run a chip only chooses what it will hear. After it, a heard track's lines go off the video and
    /// come back as they were (one step to undo each way), and a track not heard yet is listened to alone and added.
    /// </summary>
    void ToggleSource(CaptionSourceChip chip)
    {
        string key = chip.Key;
        if (Project.HeardSources.Count == 0)
            _sourceChoice[key] = !chip.IsOn;
        else if (!chip.Heard)
        {
            ShowingIntro = false; // the run shows how far it is where every run does
            SourceTask = MakeCaptions(chip);
        }
        else if (chip.IsOn)
        {
            var off = Project.Items.OfType<TextItem>().Where(line => line.Group != null && line.Source == key).ToList();
            var next = Project with { OffCaptions = [.. Project.OffCaptions, .. off] };
            foreach (var line in off)
                next = next.Without(line.Id);
            Apply(Restacked(next));
        }
        else
        {
            var next = Project with { OffCaptions = [.. Project.OffCaptions.Where(line => line.Source != key)] };
            Apply(Restacked(next, [.. Project.OffCaptions.Where(line => line.Source == key).Select(LikeShown)]));
        }
        chip.Refresh(); // the press checked it by itself: it shows what is true
    }

    /// <summary>
    /// A line that was off, looking like the captions shown now (they may have been restyled since): their colour, size,
    /// style, font and motions, its box fitted, on the bottom row again when it stood on a row.
    /// </summary>
    TextItem LikeShown(TextItem line)
    {
        if (Project.Items.OfType<TextItem>().FirstOrDefault(shown => shown.Group != null) is not { } like)
            return line;
        double margin = Project.Frame != null ? Captions.TallBottomMargin : Captions.BottomMargin;
        var styled = Refit(line with { ColorHex = like.ColorHex, SizeRel = like.SizeRel, Effect = like.Effect, Font = like.Font, Group = like.Group, In = like.In, Out = like.Out }, line);
        return Captions.Row(line, margin) < 0 || styled.Box == line.Box ? styled
            : styled with { Box = new System.Windows.Rect(styled.Box.X, Math.Max(0, 1 - margin - styled.Box.Height), styled.Box.Width, styled.Box.Height) };
    }

    /// <summary>
    /// The captions shown placed on their rows again (<see cref="Captions.Stack"/>) with <paramref name="added"/> among
    /// them: a track's lines went or came. Lines said over each other share two tracks of the timeline, one a row, not a
    /// track for every such line.
    /// </summary>
    static EditProject Restacked(EditProject p, IReadOnlyList<TextItem>? added = null)
    {
        double margin = p.Frame != null ? Captions.TallBottomMargin : Captions.BottomMargin;
        var lines = p.Items.OfType<TextItem>().Where(line => line.Group != null).ToList();
        var stacked = Captions.Stack(added == null ? lines : [.. lines, .. added], margin, keep: true); // a press never costs a line
        int Row(TextItem line) => line.Box.Bottom < 1 - margin - 1e-6 ? 1 : 0;
        // Lines over each other: the edit keeps its tracks from here on (as it does once a layer is moved), so that a row
        // of captions is one track; worked out anew each time, every such line would get a track of its own.
        if (stacked.Any(line => Row(line) == 1))
            p = Tracks.Packed(p);
        var rows = new Guid[2]; // the track each row's lines are on
        foreach (var line in stacked.Where(s => lines.Any(l => l.Id == s.Id)))
        {
            if (!lines.Contains(line))
                p = p.With(line with { Track = default }); // on another row or starting later: on the track it has
            if (rows[Row(line)] == default)
                rows[Row(line)] = p.Items.First(i => i.Id == line.Id).Track;
        }
        foreach (var line in stacked.Where(s => lines.All(l => l.Id != s.Id)))
        {
            // A line that was on a track before (turned off, now on again) asks for it; a new one for its row's.
            p = p.With(line.Track != default ? line : line with { Track = rows[Row(line)] });
            if (rows[Row(line)] == default)
                rows[Row(line)] = p.Items.First(i => i.Id == line.Id).Track;
        }
        return p;
    }

    /// <summary>
    /// Downloads the model if agreed, listens to the tracks that are on and adds every line as a caption in place of any
    /// made before, the ones turned off too (one step to undo; typed texts stay); then all the captions are chosen, so one
    /// change restyles them all. With <paramref name="only"/>, that track alone is heard and its lines join the captions
    /// there, looking as they do.
    /// </summary>
    async Task MakeCaptions(CaptionSourceChip? only = null)
    {
        var run = _captionsRun = new CancellationTokenSource();
        CaptionsBusy = true;
        CaptionsProgress = 0;
        bool downloading = false;
        string language = CaptionLanguage;
        try
        {
            if (!_captions!.Ready(language))
            {
                downloading = true;
                CaptionsStatus = Text.Format("editor.captions.downloading", 0);
                await _captions!.Download(language, Reporter("editor.captions.downloading"), run.Token);
                CaptionsProgress = 0;
                downloading = false;
            }
            CaptionsStatus = Text.Format("editor.captions.listening", 0);
            // The game's characters are heard with the game's track; their lines stay aside unless their chip was turned on.
            var characters = CaptionSources.FirstOrDefault(c => c.Key == CaptionSource.Characters);
            bool apart = characters is not { Shown: true, IsOn: true }; // a chip never seen was never turned on
            IReadOnlyList<CaptionSource> heard = only != null ? [only.Source] : [.. CaptionSources.Where(c => c.IsOn && c != characters).Select(c => c.Source)];
            IReadOnlyList<Caption> lines = heard.Count == 0 ? []
                : await _captions!.Listen(Project.Source, [.. heard.Select(s => s.Stream)], language, Reporter("editor.captions.listening"), run.Token);
            // An added track's lines look like the captions there (the user may have restyled them since).
            var like = only == null ? null : Project.Items.Concat(Project.OffCaptions).OfType<TextItem>().FirstOrDefault(line => line.Group != null);
            IReadOnlyList<TextItem> Made(IEnumerable<Caption> said)
            {
                var made = Captions.ToItems(said, like == null ? MeasureText : text => MeasureLike(like, text), like?.ColorHex ?? _textColor, like?.SizeRel ?? _textSize,
                    like?.Effect ?? _textEffect, like?.Font ?? _textFont, Project.Frame != null ? Captions.TallBottomMargin : Captions.BottomMargin);
                return like == null ? made : [.. made.Select(line => line with { Group = like.Group, In = like.In, Out = like.Out })];
            }
            var items = Made(lines.Where(line => !apart || line.Source != CaptionSource.Characters));
            var aside = Made(lines.Where(line => apart && line.Source == CaptionSource.Characters));
            if (items.Count > 0)
                aside = [.. aside.Select(line => line with { Group = items[0].Group })]; // one set of captions: restyled together
            if (items.Count == 0)
                CaptionsStatus = Text.Get("editor.captions.none");
            if (items.Count == 0 && aside.Count == 0 && only == null)
                return; // nothing heard: the captions there stay
            // Heard, also when nobody talked in it; the characters with the game's track.
            string[] keys = [.. heard.SelectMany(s => s.Role == Engine.Audio.TrackRole.Game ? new[] { s.Key, CaptionSource.Characters } : [s.Key])];
            var next = only != null
                ? Project with { HeardSources = [.. Project.HeardSources, .. keys], OffCaptions = [.. Project.OffCaptions, .. aside] }
                : Project with
                {
                    Items = Project.Items.Where(i => i is not TextItem { Group: not null }).ToList(),
                    OffCaptions = aside,
                    HeardSources = keys,
                };
            Apply(Restacked(next, items)); // an added track's lines take their rows among the others
            if (items.Count == 0)
                return;
            if (only == null)
            {
                _ids.Clear();
                _parts.Clear();
                _ids.AddRange(items.Select(i => i.Id));
                _mode = EditMode.None;
                _tabs.Remove(InspectorPage.Text); // new captions open on their words, as a new text does
                ChoiceChanged();
            }
            PlayheadOutput = Project.ToOutput(items[0].Start); // the first line on screen
            CaptionsStatus = Text.Format("editor.captions.added", items.Count);
        }
        catch (OperationCanceledException)
        {
            CaptionsStatus = "";
        }
        catch (Exception e) when (e is CaptionException or Engine.Share.ShareException or IOException or UnauthorizedAccessException
                                      or System.Net.Http.HttpRequestException or System.Text.Json.JsonException)
        {
            CaptionsStatus = Text.Get(FailureKey(e, downloading));
        }
        finally
        {
            if (_captionsRun == run)
            {
                _captionsRun = null;
                CaptionsBusy = false;
            }
            run.Dispose();
            RefreshSources();
        }
    }

    /// <summary>The line the user reads for a failure (its own words go to the log): a broken download, else the captions' own.</summary>
    internal static string FailureKey(Exception e, bool downloading)
    {
        if (downloading && e is System.Net.Http.HttpRequestException or IOException)
        {
            Engine.ObsLog.Warn($"captions: {e.GetType().Name} {CaptionException.Download}: {e.Message}");
            return CaptionException.Download;
        }
        return UserErrors.Key(e, CaptionException.Failed, "captions");
    }

    /// <summary>The explainer's spoken-language drop-down: detected, or one of Kairos's languages.</summary>
    public IReadOnlyList<Option> CaptionLanguages { get; } =
    [
        new(Text.Get("editor.captions.languageAuto"), Engine.Captions.CaptionLanguage.Auto),
        .. Text.Languages.Select(l => new Option(l.Name, l.Code.Split('-')[0])),
    ];

    string? _captionLanguage;

    /// <summary>The language the captions listen for, remembered on this PC (read the first time it is needed).</summary>
    public string CaptionLanguage
    {
        get => _captionLanguage ??= Engine.Captions.CaptionLanguage.Load();
        set
        {
            if (value == CaptionLanguage)
                return;
            _captionLanguage = Engine.Captions.CaptionLanguage.Known(value);
            Engine.Captions.CaptionLanguage.Save(_captionLanguage);
            Raise();
            // Arabic wants its own model: the question and its size follow the language.
            Raise(nameof(NeedsDownload));
            Raise(nameof(IntroButton));
            Raise(nameof(DownloadQuestion));
        }
    }

    IProgress<double> Reporter(string key) => new Progress<double>(value =>
    {
        if (!CaptionsBusy)
            return;
        CaptionsProgress = value;
        CaptionsStatus = Text.Format(key, (int)(value * 100));
    });

    /// <summary>The box a text needs in the picture, with the text settings' size and font.</summary>
    Size MeasureText(string text) =>
        ItemRenderer.BoxSize(new TextItem(Guid.Empty, 0, 0, text, default, _textColor, _textSize, _textEffect, _textFont), new Size(FrameAspect * 1000, 1000));

    /// <summary>The box <paramref name="text"/> needs when it looks like <paramref name="like"/>.</summary>
    Size MeasureLike(TextItem like, string text) => ItemRenderer.BoxSize(like with { Text = text, WordStarts = null }, new Size(FrameAspect * 1000, 1000));

    /// <summary>
    /// A restyled text keeps its box when only the colour, style or place changed; new words, a new size or a new font
    /// fit the box to the text, centred where it was and standing on the same line.
    /// </summary>
    TextItem Refit(TextItem styled, TextItem old)
    {
        if (styled.SizeRel == old.SizeRel && styled.Font == old.Font && styled.Text == old.Text)
            return styled;
        var size = ItemRenderer.BoxSize(styled, new Size(FrameAspect * 1000, 1000));
        double x = Math.Clamp(styled.Box.X + styled.Box.Width / 2 - size.Width / 2, 0, Math.Max(0, 1 - size.Width));
        double y = Math.Clamp(styled.Box.Bottom - size.Height, 0, Math.Max(0, 1 - size.Height));
        return styled with { Box = new Rect(x, y, size.Width, size.Height) };
    }
}
