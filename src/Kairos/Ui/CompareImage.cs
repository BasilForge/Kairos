using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Kairos.Ui;

/// <summary>
/// One picture two ways, split by a line the user drags (or moves with the arrow keys): <see cref="Before"/> on the
/// left of it, <see cref="After"/> on the right, filling the control (cropped, never stretched), its corners rounded.
/// Always drawn left to right, so a picture is never mirrored in a right-to-left language.
/// </summary>
public sealed class CompareImage : FrameworkElement
{
    public static readonly DependencyProperty BeforeProperty = DependencyProperty.Register(nameof(Before), typeof(ImageSource), typeof(CompareImage),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AfterProperty = DependencyProperty.Register(nameof(After), typeof(ImageSource), typeof(CompareImage),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SplitProperty = DependencyProperty.Register(nameof(Split), typeof(double), typeof(CompareImage),
        new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender, null, (_, v) => Math.Clamp((double)v, 0, 1)));

    public ImageSource? Before { get => (ImageSource?)GetValue(BeforeProperty); set => SetValue(BeforeProperty, value); }
    public ImageSource? After { get => (ImageSource?)GetValue(AfterProperty); set => SetValue(AfterProperty, value); }
    /// <summary>Where the line is, 0 (all after) to 1 (all before).</summary>
    public double Split { get => (double)GetValue(SplitProperty); set => SetValue(SplitProperty, value); }

    public CompareImage()
    {
        Focusable = true;
        FlowDirection = FlowDirection.LeftToRight;
        Cursor = Cursors.SizeWE;
        FocusVisualStyle = null;
    }

    static readonly Pen Line = Frozen(new Pen(Brushes.White, 2));
    static readonly Brush Knob = Frozen(new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)));
    static readonly Brush KnobArrow = Frozen(new SolidColorBrush(Color.FromRgb(40, 30, 32)));

    static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var all = new Rect(RenderSize);
        if (all.Width <= 0 || all.Height <= 0)
            return;
        dc.PushClip(new RectangleGeometry(all, 8, 8));
        dc.DrawRectangle(Brushes.Black, null, all);
        double at = Math.Round(all.Width * Split);
        if (After is { } after)
            Fill(dc, after, all);
        if (Before is { } before)
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, at, all.Height)));
            Fill(dc, before, all);
            dc.Pop();
        }
        dc.DrawLine(Line, new Point(at, 0), new Point(at, all.Height));
        var middle = new Point(at, all.Height / 2);
        dc.DrawEllipse(Knob, null, middle, 13, 13);
        // Two small arrows on the knob: it moves both ways
        var arrows = new StreamGeometry();
        using (var g = arrows.Open())
        {
            g.BeginFigure(new Point(at - 4, middle.Y - 5), true, true);
            g.LineTo(new Point(at - 9, middle.Y), true, false);
            g.LineTo(new Point(at - 4, middle.Y + 5), true, false);
            g.BeginFigure(new Point(at + 4, middle.Y - 5), true, true);
            g.LineTo(new Point(at + 9, middle.Y), true, false);
            g.LineTo(new Point(at + 4, middle.Y + 5), true, false);
        }
        arrows.Freeze();
        dc.DrawGeometry(KnobArrow, null, arrows);
        dc.Pop();
    }

    /// <summary>The picture over the whole box, cropped to keep its shape.</summary>
    static void Fill(DrawingContext dc, ImageSource image, Rect box)
    {
        double scale = Math.Max(box.Width / image.Width, box.Height / image.Height);
        double w = image.Width * scale, h = image.Height * scale;
        dc.DrawImage(image, new Rect((box.Width - w) / 2, (box.Height - h) / 2, w, h));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        CaptureMouse();
        Follow(e);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured)
            Follow(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        e.Handled = true;
    }

    void Follow(MouseEventArgs e)
    {
        if (ActualWidth > 0)
            Split = e.GetPosition(this).X / ActualWidth;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right)
        {
            Split += e.Key == Key.Left ? -0.05 : 0.05;
            e.Handled = true;
        }
    }
}
