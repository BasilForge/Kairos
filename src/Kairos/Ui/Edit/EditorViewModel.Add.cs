using System.IO;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- adding clips and sounds

    /// <summary>
    /// Where joined clips of clips in <paramref name="clipsRoot"/> are kept while the editor is open: on the clips' own drive
    /// (Windows's drive fills up otherwise), in this account's private folder there, never in the clips folder itself.
    /// </summary>
    public static string WorkFolderFor(string clipsRoot) => Engine.Replay.DiskReplayPlace.Folder(null, clipsRoot, ClipJoiner.WorkName);

    public string WorkFolder => WorkFolderFor(ClipsRoot);

    /// <summary>Left behind by an editor that did not close (a crash, the PC turned off): 1.2's first place, and the clips drive's.</summary>
    public static void CleanWorkFolder(string clipsRoot)
    {
        foreach (string folder in new[] { Path.Combine(SettingsStore.LocalDataDir, ClipJoiner.WorkName), WorkFolderFor(clipsRoot) }.Distinct(StringComparer.OrdinalIgnoreCase))
            Engine.Replay.DiskReplayPlace.RemoveUserFolder(folder); // one still in use stays: next time
    }

    /// <summary>The free space of the drive at a root ("D:\"); tests stand in for it.</summary>
    internal static Func<string, long> FreeBytes = root => new DriveInfo(root).AvailableFreeSpace;

    /// <summary>What the editor says when <paramref name="drive"/> lacks <paramref name="more"/> bytes for a join.</summary>
    public static string NoSpace(string drive, long more) =>
        Text.Format("editor.add.noSpace", Text.Ltr(drive), SettingsViewModel.FormatSize(more));

    readonly List<string> _workFiles = [];
    readonly double _originalDuration;

    /// <summary>The file the editor was opened on: joined clips are saved beside it, under its name.</summary>
    public string OriginalSource { get; private set; } = "";

    /// <summary>The source is a working file: there is no original to replace.</summary>
    public bool IsJoined => !string.Equals(Project.Source, OriginalSource, StringComparison.OrdinalIgnoreCase);

    /// <summary>The Library's folder (set by the window): the picker lists its games.</summary>
    public string ClipsRoot { get; set; } = "";

    bool _joining;

    /// <summary>Puts these clips after the edit, in this order; a failure leaves it as it was and says why.</summary>
    public async Task AddVideosAsync(IReadOnlyList<string> clips)
    {
        if (clips.Count == 0 || IsPicture)
            return;
        using var stop = new CancellationTokenSource();
        _joining = true;
        BeginSaving(false, stop.Cancel);
        try
        {
            var project = Project;
            string folder = WorkFolder;
            for (int i = 0; i < clips.Count; i++)
            {
                string clip = clips[i], from = project.Source;
                int done = i;
                var step = new Progress<double>(v => ReportSaving((done + v) / clips.Count));
                long more = await Task.Run(() =>
                {
                    Engine.Replay.DiskReplayPlace.EnsurePrivate(folder); // clip content: as private as the replay's ring
                    return ClipJoiner.RoomFor(from, clip) - FreeBytes(Path.GetPathRoot(Path.GetFullPath(folder))!);
                });
                if (more > 0)
                {
                    FailSaving(NoSpace(Path.GetPathRoot(Path.GetFullPath(folder))!.TrimEnd('\\'), more), whole: true);
                    return;
                }
                var joined = await Task.Run(() => ClipJoiner.Join(from, clip, folder, step, stop.Token));
                _workFiles.Add(joined.Path);
                project = project with
                {
                    Source = joined.Path,
                    Duration = joined.AddedEnd,
                    Kept = [.. project.Kept, new ClipSpan(joined.AddedStart, joined.AddedEnd)],
                };
            }
            if (project.Frame is { Kind: FrameKind.Camera } camera)
            {
                // The joined file has no camera: the camera layout becomes the crop, in the same step.
                var fill = new FrameLayout(FrameKind.Fill, camera.Position);
                project = Remap(project, fill, Aspect, FrameLayout.Aspect) with { Frame = fill };
            }
            Apply(project);
            EndSaving();
        }
        catch (OperationCanceledException)
        {
            EndSaving();
        }
        catch (Exception e) when (e is ShareException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            FailSaving(App.UserErrors.Line(e, "error.generic", "editor add"));
        }
        finally
        {
            _joining = false;
            DropUnreachableWorkFiles(); // a join on the way to the last one, or one that failed
        }
    }

    /// <summary>
    /// Puts each sound on a layer of its own from the playhead on (on the edit's time), the next one after it. One of Kairos's
    /// own is given, and kept, by its name (<see cref="KairosSounds.File"/>).
    /// </summary>
    public void AddSounds(IReadOnlyList<string> files)
    {
        double at = PlayheadOutput;
        var next = Project;
        foreach (string file in files)
        {
            double seconds;
            try
            {
                seconds = ClipTranscoder.SoundSeconds(KairosSounds.Resolve(file));
            }
            catch (ShareException)
            {
                continue; // not a sound we can read
            }
            if (seconds <= 0 || at >= next.OutputDuration)
                continue;
            double end = Math.Min(at + seconds, next.OutputDuration);
            next = next.With(new SoundItem(Guid.NewGuid(), at, end, file) { FileSeconds = seconds, Kind = KairosSounds.KeyOf(file) != null ? SoundKind.Kairos : SoundKind.File });
            at = end;
        }
        Apply(next);
    }

    /// <summary>Working files no undo or redo can reach any more go (one still being read stays until the editor closes).</summary>
    void DropUnreachableWorkFiles() => _workFiles.RemoveAll(f =>
    {
        if (_history.Uses(f))
            return false;
        try
        {
            File.Delete(f); // once, on the window's thread: no waiting for a reader
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    });

    /// <summary>
    /// Puts each picture over the video at the playhead (for <see cref="EditGeometry.NewItemSeconds"/>), in the middle, 30 % of
    /// the frame wide in its own shape; they are chosen, ready to move. A file that cannot be read is skipped.
    /// </summary>
    /// <param name="wide">How much of the frame's width each takes.</param>
    public void AddImages(IReadOnlyList<string> files, double wide = 0.3)
    {
        var (start, end) = EditGeometry.NewItemTime(Project, PlayheadOutput);
        var next = Project;
        var added = new List<EditItem>();
        foreach (string file in files)
        {
            if (ImageCache.PixelSize(file) is not { } px || px.Width <= 0)
                continue;
            double w = wide, h = w * FrameAspect * px.Height / px.Width;
            if (h > 0.9)
                (w, h) = (w * 0.9 / h, 0.9); // a tall picture on a wide frame
            var image = new ImageItem(Guid.NewGuid(), start, end, file, new System.Windows.Rect((1 - w) / 2, (1 - h) / 2, w, h));
            next = next.With(image);
            added.Add(image);
        }
        if (added.Count == 0)
            return;
        Apply(next);
        SetChoice(added);
    }

    /// <summary>The editor is closing: its working files go.</summary>
    public void DeleteWorkFiles()
    {
        foreach (string file in _workFiles)
            ClipTranscoder.TryDelete(file);
        _workFiles.Clear();
    }
}
