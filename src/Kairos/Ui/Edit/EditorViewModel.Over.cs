using System.IO;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

/// <summary>A video over the video (Advanced): put there from the Media pane; its sound's level and mute (its fades are with the sounds').</summary>
public sealed partial class EditorViewModel
{
    /// <summary>
    /// Puts each video over the picture from the playhead on, for as long as its file lasts (or the clip): in the middle, 30 %
    /// of the frame wide in its own shape, chosen. A file that cannot be read is skipped. One more than
    /// <see cref="VideoItem.Max"/> at one time is refused, and the tool row's note says so (until one is next put in).
    /// </summary>
    public void AddOverVideos(IReadOnlyList<string> files)
    {
        if (IsPicture || Project.ToSource(PlayheadOutput) is not { } start)
            return;
        var next = Project;
        var added = new List<EditItem>();
        bool refused = false;
        foreach (string file in files)
        {
            MediaInfo info;
            try
            {
                info = ClipTranscoder.Probe(file);
            }
            catch (Exception e) when (e is ShareException or IOException)
            {
                continue; // not a video we can read
            }
            double end = Math.Min(next.Duration, start + info.Duration);
            if (info.Width <= 0 || info.Height <= 0 || end - start < TimelineMath.MinItemSeconds)
                continue;
            if (!next.CanAddVideoAt(start, end))
            {
                CaptionsStatus = Text.Get("editor.over.max");
                refused = true;
                break;
            }
            double w = 0.3, h = w * FrameAspect * info.Height / info.Width;
            if (h > 0.9)
                (w, h) = (w * 0.9 / h, 0.9); // a tall video on a wide frame
            var video = new VideoItem(Guid.NewGuid(), start, end, file, 0, new System.Windows.Rect((1 - w) / 2, (1 - h) / 2, w, h))
            {
                FileSeconds = info.Duration, HasSound = info.AudioCodec != null,
            };
            next = next.With(video);
            added.Add(video);
        }
        if (added.Count == 0)
            return;
        Apply(next);
        SetChoice(added);
        if (!refused)
            OverAdded();
    }

    /// <summary>Something was put in and nothing refused: the note that a video was refused goes (any other note stays).</summary>
    void OverAdded()
    {
        if (CaptionsStatus == Text.Get("editor.over.max"))
            CaptionsStatus = "";
    }

    /// <summary>The one chosen video over the picture.</summary>
    VideoItem? ChosenOver => SelectedItems is [VideoItem video] ? video : null;

    /// <summary>Its page has its sound's level, mute and fades: in Advanced, when its file has sound.</summary>
    public bool ShowsOverSound => IsAdvanced && ChosenOver is { HasSound: true };

    public double OverLevel
    {
        get => ChosenOver?.Level ?? 1;
        set
        {
            if (ChosenOver is not { } video)
                return;
            Amend("over-level:" + video.Id, Project.With(video with { Level = Math.Clamp(value, 0, ClipSpan.MaxLevel) }));
            RaiseOver();
        }
    }

    public bool OverMuted
    {
        get => ChosenOver?.Muted ?? false;
        set
        {
            if (ChosenOver is not { } video || video.Muted == value)
                return;
            Apply(Project.With(video with { Muted = value }));
            RaiseOver();
        }
    }

    public string OverLevelLabel => Percent(OverMuted ? 0 : OverLevel);

    void RaiseOver()
    {
        foreach (string name in new[] { nameof(ShowsOverSound), nameof(OverLevel), nameof(OverMuted), nameof(OverLevelLabel) })
            Raise(name);
    }
}
