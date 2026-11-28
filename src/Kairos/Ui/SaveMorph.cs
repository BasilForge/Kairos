using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Kairos.Ui;

/// <summary>
/// The Save clip button as one shape: the pill closes into a circle with a spinner while the clip is being written, shows a
/// check when it is there, opens into the saved note, and goes back to the pill. The theme's style holds the parts.
/// </summary>
public sealed class SaveMorph : Button
{
    public static readonly DependencyProperty LastClipProperty = DependencyProperty.Register(nameof(LastClip), typeof(string), typeof(SaveMorph),
        new PropertyMetadata(null, (d, e) => ((SaveMorph)d).OnLastClip(e.OldValue as string, e.NewValue as string)));

    /// <summary>The newest clip the engine has: it changing is what says "saved".</summary>
    public string? LastClip
    {
        get => (string?)GetValue(LastClipProperty);
        set => SetValue(LastClipProperty, value);
    }

    static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(8), CheckFor = TimeSpan.FromMilliseconds(420), NoteFor = TimeSpan.FromMilliseconds(1900);
    const double Circle = 40;

    enum Step { Pill, Saving, Check, Note }

    Step _step;
    FrameworkElement? _shape, _label, _spinner, _check, _note;
    readonly RotateTransform _turn = new();
    readonly DispatcherTimer _next = new();
    Spring? _width;

    public SaveMorph()
    {
        _next.Tick += (_, _) => OnTimer();
        // Its width at rest is its label's, which the language decides: the first layout gives it.
        Loaded += (_, _) => Show(_step);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _shape = GetTemplateChild("PART_Shape") as FrameworkElement;
        _label = GetTemplateChild("PART_Label") as FrameworkElement;
        _spinner = GetTemplateChild("PART_Spinner") as FrameworkElement;
        _check = GetTemplateChild("PART_Check") as FrameworkElement;
        _note = GetTemplateChild("PART_Note") as FrameworkElement;
        // Its words in the language now: a template in the app's theme keeps the text it was first read with, and the
        // window built again in another language showed "Save clip" in English (the owner, 2026-11-11).
        if (GetTemplateChild("PART_LabelText") is System.Windows.Controls.TextBlock label)
            label.Text = Kairos.App.Text.Get("status.saveNow");
        if (GetTemplateChild("PART_NoteText") is System.Windows.Controls.TextBlock note)
            note.Text = Kairos.App.Text.Get("toast.saved");
        if (_shape == null || _spinner == null)
            return;
        _spinner.RenderTransformOrigin = new Point(0.5, 0.5);
        _spinner.RenderTransform = _turn;
        _width = new Spring(v => _shape.Width = Math.Max(Circle, v), 520, 45) { Tolerance = Spring.InPixels };
        if (IsLoaded)
            Show(_step);
    }

    /// <summary>The width of its column when a row gives it one (the pill fills it); 0 when it stands alone.</summary>
    public double FillWidth
    {
        get => _fill;
        set
        {
            if (Math.Abs(_fill - value) < 0.5)
                return;
            _fill = value;
            if (_step == Step.Pill)
                Show(_step);
        }
    }
    double _fill;

    /// <summary>What it needs at rest (label or saved note, whichever is wider), whatever width a row gave it.</summary>
    public double NaturalWidth
    {
        get
        {
            ApplyTemplate();
            return Math.Max(WidthOf(_label), WidthOf(_note));
        }
    }

    double WidthOf(FrameworkElement? content)
    {
        if (content == null)
            return Circle;
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return content.DesiredSize.Width;
    }

    protected override void OnClick()
    {
        base.OnClick();
        // Only when a save can start: otherwise the engine says at once why not.
        if (_step == Step.Pill && DataContext is SettingsViewModel { State: "active" })
            Go(Step.Saving, GiveUpAfter);
    }

    /// <summary>The newest clip seen: the newest one deleted brings an older one back, which is no save.</summary>
    DateTime _newest;

    void OnLastClip(string? before, string? now)
    {
        if (string.IsNullOrEmpty(now))
            return;
        var written = File.GetLastWriteTimeUtc(now);
        bool newer = written > _newest;
        if (newer)
            _newest = written;
        // The first status only tells what was there already.
        if (!newer || (before == null && _step != Step.Saving) || !IsLoaded || !IsVisible)
            return;
        Go(Step.Check, CheckFor);
    }

    void OnTimer()
    {
        _next.Stop();
        switch (_step)
        {
            case Step.Saving:
                Go(Step.Pill, null); // nothing came: the engine has said why in its own note
                break;
            case Step.Check:
                Go(Step.Note, NoteFor);
                break;
            case Step.Note:
                Go(Step.Pill, null);
                break;
        }
    }

    void Go(Step step, TimeSpan? until)
    {
        _step = step;
        _next.Stop();
        if (until is { } time)
        {
            _next.Interval = time;
            _next.Start();
        }
        Show(step);
    }

    void Show(Step step)
    {
        if (_shape == null || _width == null)
            return;
        Fade(_label, step == Step.Pill);
        Fade(_spinner, step == Step.Saving);
        Fade(_check, step == Step.Check);
        Fade(_note, step == Step.Note);
        // The button keeps its place while its shape closes: what stands beside it never slides under the mouse.
        MinWidth = Math.Max(WidthOf(_label), WidthOf(_note));
        double target = step switch
        {
            Step.Pill => Math.Max(WidthOf(_label), _fill),
            Step.Note => WidthOf(_note),
            _ => Circle,
        };
        if (IsLoaded && _width.Value > 0 && !double.IsNaN(_shape.Width))
            _width.To(target);
        else
            _width.Jump(target);
        if (step == Step.Saving)
        {
            var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.7)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(spin, 60); // a turning spinner looks the same at 60 a second as at every frame of a 279 Hz screen
            _turn.BeginAnimation(RotateTransform.AngleProperty, spin);
        }
        else
            _turn.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    static void Fade(FrameworkElement? part, bool show) =>
        part?.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(Spring.Immediate ? 0 : 140)));
}
