using System.IO;
using System.Windows.Input;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

/// <summary>One choice in a list on the export page.</summary>
public sealed record ExportItem(string Label, int Value);

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- the export page

    string _exportName = "", _exportFolder = "", _exportFormat = "h264", _sourceCodec = "h264";
    int _exportHeight, _exportFps, _exportMb, _exportMbps;
    bool _exportReplace, _exportCover;
    ExportQuality _exportQuality;
    long _sourceBytes;

    /// <summary>The page opens as the clip is: H.264, its size and frames, beside it under a new name.</summary>
    public void PrepareExport()
    {
        _exportName = Path.GetFileNameWithoutExtension(EditJobs.NewCopyPath(OriginalSource));
        _exportFolder = Path.GetDirectoryName(OriginalSource) ?? "";
        (_exportFormat, _exportHeight, _exportFps, _exportMb, _exportReplace, _exportQuality, _exportCover, _exportMbps) = ("h264", 0, 0, 0, false, ExportQuality.AsRecorded, false, 0);
        try
        {
            _sourceBytes = new FileInfo(Project.Source).Length;
            _sourceCodec = ClipTranscoder.Probe(Project.Source).VideoCodec;
            // A trim alone opens on the clip's own format (copied without a new encode); any other edit on H.264, unless
            // the clip is wider than H.264 takes.
            _exportFormat = !IsJoined && Project.PlainTrim != null && _sourceCodec is "h264" or "hevc" or "av1"
                ? _sourceCodec : EditExporter.DefaultFormat(_sourceCodec, LongSide);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ShareException)
        {
            // The size says nothing then; the export itself reports what is wrong.
            _sourceBytes = 0;
        }
        RaiseExport();
    }

    int StoredHeight => _aspect > 0 ? (int)Math.Round(SourceWidth / _aspect) : 0;

    /// <summary>The clip's width; turned by a quarter, its longer side.</summary>
    int LongSide => Project.Turned.Quarter ? Math.Max(SourceWidth, StoredHeight) : SourceWidth;

    /// <summary>The clip's height; turned by a quarter, its shorter side: what a size asked for means on a tall picture, as on a 9:16 frame.</summary>
    int SourceHeight => Project.Turned.Quarter ? Math.Min(SourceWidth, StoredHeight) : StoredHeight;

    public string ExportName { get => _exportName; set { _exportName = value; Raise(nameof(ExportName)); } }

    public string ExportFolder { get => _exportFolder; set { _exportFolder = value; RaiseExport(); } }

    public string ExportFormat { get => _exportFormat; set { _exportFormat = value; RaiseExport(); } }

    public bool ExportIsH264 { get => _exportFormat == "h264"; set { if (value) ExportFormat = "h264"; } }
    public bool ExportIsHevc { get => _exportFormat == "hevc"; set { if (value) ExportFormat = "hevc"; } }
    public bool ExportIsAv1 { get => _exportFormat == "av1"; set { if (value) ExportFormat = "av1"; } }
    public bool ExportIsGif { get => _exportFormat == "gif"; set { if (value) ExportFormat = "gif"; } }

    /// <summary>A GIF has its own size and frames, and no size target.</summary>
    public bool ExportHasPictureChoices => _exportFormat != "gif";

    /// <summary>Joined clips have no one original to replace.</summary>
    public bool ExportCanReplace => ExportHasPictureChoices && !IsJoined;

    public IReadOnlyList<ExportItem> ExportHeights => [.. ExportRules.Heights(SourceHeight).Select(h => new ExportItem(h == 0 ? Text.Get("export.source") + (SourceHeight > 0 ? $" ({SourceHeight}p)" : "") : h + "p", h))];

    public IReadOnlyList<ExportItem> ExportFrameRates => [.. ExportRules.FrameRates(_sourceFps).Select(f => new ExportItem(f == 0 ? Text.Get("export.source") + (_sourceFps > 0 ? $" ({Math.Round(_sourceFps)})" : "") : f.ToString(System.Globalization.CultureInfo.InvariantCulture), f))];

    public IReadOnlyList<ExportItem> ExportSizes => [new ExportItem(Text.Get("export.noCompress"), 0), .. new[] { 500, 100, 50, 20 }.Select(m => new ExportItem(m + " MB", m))];

    public int ExportHeight { get => _exportHeight; set { _exportHeight = value; RaiseExport(); } }

    public int ExportFps { get => _exportFps; set { _exportFps = value; RaiseExport(); } }

    public int ExportMb { get => _exportMb; set { _exportMb = value; RaiseExport(); } }

    public bool ExportReplace { get => _exportReplace; set { _exportReplace = value; RaiseExport(); } }

    /// <summary>The quality and the cover picture are Advanced's, and not a GIF's (Simple's page is as it was).</summary>
    public bool ShowsExportMore => IsAdvanced && ExportHasPictureChoices;

    /// <summary>Each level with the rate it writes this clip at, as the page now asks (format, size, frames).</summary>
    public IReadOnlyList<ExportItem> ExportQualityLevels =>
    [
        Rated("export.quality.recorded", ExportQuality.AsRecorded), Rated("quality.high", ExportQuality.High),
        Rated("quality.balanced", ExportQuality.Balanced), Rated("export.quality.small", ExportQuality.Small),
        new(Text.Get("export.quality.custom"), (int)ExportQuality.Custom),
    ];

    ExportItem Rated(string key, ExportQuality quality) =>
        new(RateMbps(quality) is > 0 and var mbps ? $"{Text.Get(key)} · \u200E{MbpsText(mbps)}" : Text.Get(key), (int)quality); // the mark keeps "9.3 Mbps" left to right in Arabic

    /// <summary>The rate a level writes at, in megabits a second (0: the clip's size is not known).</summary>
    double RateMbps(ExportQuality quality) => ExportRules.EstimateBytes(ExportChoice with { Quality = quality, MaxMb = 0, LastSeconds = 0 },
        _sourceBytes, Project.Duration, _sourceCodec, SourceHeight, _sourceFps, 1, LongSide) * 8 / 1e6;

    static string MbpsText(double mbps) => (mbps >= 10 ? Math.Round(mbps).ToString(System.Globalization.CultureInfo.InvariantCulture)
        : mbps.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)) + " Mbps";

    public int ExportQualityLevel
    {
        get => (int)_exportQuality;
        set
        {
            _exportQuality = (ExportQuality)value;
            if (_exportQuality == ExportQuality.Custom && _exportMbps == 0)
                _exportMbps = Math.Clamp((int)Math.Round(RateMbps(ExportQuality.Balanced)), 1, ExportMbpsMax); // starts where Balanced is
            RaiseExport();
        }
    }

    /// <summary>The rate is picked by hand.</summary>
    public bool ShowsExportCustom => ShowsExportMore && _exportQuality == ExportQuality.Custom;

    /// <summary>The most the rate goes to: the clip's own (more makes it bigger, never better); 100 when its size is not known.</summary>
    public int ExportMbpsMax => RateMbps(ExportQuality.AsRecorded) is > 0 and var own ? Math.Max(2, (int)Math.Ceiling(own)) : 100;

    public double ExportMbps { get => _exportMbps; set { _exportMbps = Math.Clamp((int)Math.Round(value), 1, ExportMbpsMax); RaiseExport(); } }

    public string ExportMbpsLabel => MbpsText(_exportMbps);

    /// <summary>The picture at the playhead is saved beside the clip.</summary>
    public bool ExportWithCover { get => _exportCover; set { _exportCover = value; RaiseExport(); } }

    /// <summary>What the chosen format is good and bad at.</summary>
    public string ExportNote => Text.Get("export.note." + _exportFormat);

    /// <summary>The longest stretch that still looks clear at the chosen size; infinity with none.</summary>
    double ExportClearSeconds => _exportMb > 0 && _exportFormat != "gif"
        ? SharePlanner.SecondsThatFit(SharePlanner.CopySpec(_exportMb), Math.Max(2, SourceWidth), Math.Max(2, SourceHeight), false)
        : double.PositiveInfinity;

    public bool ExportTooLong => Project.OutputDuration > ExportClearSeconds;

    public string ExportTooLongNote => ExportTooLong
        ? Text.Format("export.tooLong", (int)ExportClearSeconds, _exportMb)
        : "";

    public string ExportButton => ExportTooLong ? Text.Format("export.lastSeconds", (int)ExportClearSeconds) : Text.Get(IsPicture ? "editor.save" : "export.button");

    public string ExportTitle => Text.Get(IsPicture ? "editor.save" : "export.title");

    public ExportChoice ExportChoice => new(_exportName, _exportFolder, _exportFormat, _exportHeight, _exportFps, _exportMb, _exportReplace && _exportFormat != "gif" && !IsJoined,
        ExportTooLong ? Math.Floor(ExportClearSeconds) : 0, ShowsExportMore ? _exportQuality : ExportQuality.AsRecorded, ShowsExportMore && _exportCover, PlayheadOutput,
        ShowsExportCustom ? _exportMbps : 0);

    public string ExportEstimate
    {
        get
        {
            long bytes = ExportRules.EstimateBytes(ExportChoice, _sourceBytes, Project.Duration, _sourceCodec, SourceHeight, _sourceFps, Project.OutputDuration, LongSide);
            return bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} GB" : $"{Math.Max(1, bytes / 1_000_000)} MB";
        }
    }

    public ICommand ChooseExportFolderCommand => _chooseExportFolder ??= new RelayCommand(_ =>
    {
        if (App.SideEffects.Held("folder picker"))
            return;
        var dialog = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = Directory.Exists(_exportFolder) ? _exportFolder : "" };
        if (dialog.ShowDialog() == true)
            ExportFolder = dialog.FolderName;
    });

    ICommand? _chooseExportFolder;

    void RaiseExport()
    {
        foreach (string name in new[] { nameof(ExportName), nameof(ExportFolder), nameof(ExportFormat), nameof(ExportIsH264), nameof(ExportIsHevc), nameof(ExportIsAv1), nameof(ExportIsGif),
                     nameof(ExportHasPictureChoices), nameof(ExportCanReplace), nameof(ExportHeights), nameof(ExportFrameRates), nameof(ExportHeight), nameof(ExportFps), nameof(ExportMb), nameof(ExportReplace), nameof(ExportNote),
                     nameof(ShowsExportMore), nameof(ExportQualityLevels), nameof(ExportQualityLevel), nameof(ShowsExportCustom), nameof(ExportMbpsMax), nameof(ExportMbps),
                     nameof(ExportMbpsLabel), nameof(ExportWithCover),
                     nameof(ExportTooLong), nameof(ExportTooLongNote), nameof(ExportButton), nameof(ExportEstimate) })
            Raise(name);
    }

    // ---------------------------------------------------------------- after saving

    /// <summary>The save is written: the page offers what comes next instead of leaving by itself.</summary>
    public bool SaveAsksNext { get; private set; }

    /// <summary>What the user chose after saving: "folder", "share" or "done".</summary>
    public event Action<string>? NextChosen;

    public void AskNext()
    {
        SaveAsksNext = true;
        Raise(nameof(SaveAsksNext));
    }

    public ICommand NextCommand => _next ??= new RelayCommand(what => NextChosen?.Invoke((string)what!));

    ICommand? _next;
}
