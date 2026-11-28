using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- drafts (an edit kept by itself while it is made)

    string _draftFolder = EditDraft.DefaultFolder;
    DispatcherTimer? _draftTimer;
    EditProject? _draft;
    ICommand? _continueDraft, _dropDraft;

    /// <summary>Where drafts are kept (tests: a folder of their own).</summary>
    public string DraftFolder { get => _draftFolder; init => _draftFolder = value; }

    /// <summary>A draft of this clip was found: the editor asks whether to go on with it.</summary>
    public bool HasDraft => _draft != null;

    /// <summary>The draft becomes the edit, one step (undo gives the fresh clip back).</summary>
    public ICommand ContinueDraftCommand => _continueDraft ??= new RelayCommand(_ =>
    {
        if (_draft is not { } draft)
            return;
        HideDraft();
        // The draft file holds neither the pointer nor the camera file's path: this opening's own come back with it.
        var continued = draft with { Pointer = Project.Pointer };
        if (draft.Frame is { Kind: FrameKind.Camera } f)
        {
            if (CameraFile != null)
                continued = continued with { Frame = f with { Camera = CameraFile } };
            else
            {
                // The camera file is gone: its layout becomes the crop, what was drawn moved with it (as a join does).
                var fill = new FrameLayout(FrameKind.Fill, f.Position);
                continued = Remap(continued, fill, Aspect, FrameLayout.Aspect) with { Frame = fill };
            }
        }
        Apply(continued);
    });

    /// <summary>The draft goes; the clip stays as it is.</summary>
    public ICommand DropDraftCommand => _dropDraft ??= new RelayCommand(_ =>
    {
        HideDraft();
        EditDraft.Delete(_draftFolder, OriginalSource);
        Raise(nameof(Takes)); // gone with it
        if (!NothingToKeep)
            DraftChanged(); // a marker put down while the question waited
    });

    /// <summary>
    /// The clip as it is and the markers the editor opened with (the recorder's): no draft. Markers put, moved or removed by
    /// hand are no edit of the clip (Export, Reset and Back's question stay off) but they are kept, in a draft.
    /// </summary>
    bool NothingToKeep => Project.IsUnchanged && Project.Markers.SequenceEqual(_openedMarkers) && Project.OffCaptions.Count == 0; // captions all turned off are still lines

    /// <summary>Asks for this clip's draft, when there is one.</summary>
    public void LookForDraft()
    {
        _draft = EditDraft.Load(_draftFolder, OriginalSource, _originalDuration);
        EditDraft.Warm(Project);
        Raise(nameof(HasDraft));
    }

    /// <summary>Shows <paramref name="draft"/> as this clip's draft (the render harness).</summary>
    internal void OfferDraft(EditProject draft)
    {
        _draft = draft;
        Raise(nameof(HasDraft));
    }

    void HideDraft()
    {
        _draft = null;
        Raise(nameof(HasDraft));
    }

    /// <summary>
    /// The edit changed: the draft is written a second after the last change (nothing runs while nothing changes). A draft
    /// still on offer is neither written over nor removed meanwhile (a stray click while the question waits would lose
    /// it): it goes by the answer, Continue making it the edit, Start over dropping it and drafting what was done since.
    /// </summary>
    void DraftChanged()
    {
        if (_draft != null)
            return;
        if (IsJoined)
            return; // a working file goes when the editor closes: nothing to come back to
        if (_draftTimer == null)
        {
            _draftTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _draftTimer.Tick += (_, _) => SaveDraft();
        }
        _draftTimer.Stop();
        _draftTimer.Start();
    }

    /// <summary>Writes the draft now (nothing to keep removes it); quietly nothing when the folder cannot be written.</summary>
    public void SaveDraft()
    {
        _draftTimer?.Stop();
        if (IsJoined || _draft != null) // a draft on offer stays as it is until it is answered
            return;
        try
        {
            if (NothingToKeep)
                EditDraft.Delete(_draftFolder, OriginalSource, takes: false); // a take undone can be redone: its file stays while the editor is open
            else
                EditDraft.Save(_draftFolder, OriginalSource, Project);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // No draft this time; the edit itself is untouched.
        }
    }

    /// <summary>The draft's file as the save starts: a replaced original is another file afterwards, so another draft name.</summary>
    string? _draftOfSave;

    void NoteDraftOfSave()
    {
        try
        {
            // A draft still on offer is not this edit's: saving never takes it (nor its takes) along
            _draftOfSave = _draft != null ? null : EditDraft.PathFor(_draftFolder, OriginalSource);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _draftOfSave = null; // the clip cannot be read: it has no draft either
        }
    }

    /// <summary>The edit was saved: its draft goes, and one still waiting for its second is never written.</summary>
    void DropDraftOfSave()
    {
        _draftTimer?.Stop();
        if (_draftOfSave != null)
            EditDraft.DeleteFile(_draftOfSave);
        _draftOfSave = null;
    }

    /// <summary>
    /// The editor is closing (Back, or the window itself): a take still recording lands, a draft still waiting for its
    /// second is written now; takes left without a draft go.
    /// </summary>
    public void FlushDraft()
    {
        StopRecording(); // the microphone is let go, the take's file closed
        if (_draftTimer?.IsEnabled == true)
            SaveDraft();
        if (!_saving) // a save still reads them; saved, its draft goes and they with it
            EditDraft.DropLoneTakes(_draftFolder, OriginalSource);
    }
}
