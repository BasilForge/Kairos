using System.Windows;
using System.Windows.Media;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>
/// An added sound's fades on its bar (Advanced): a shaded slope at each faded end, and on the one chosen sound a dot near
/// the bar's top at each end, dragged to where the fade in ends or the fade out starts.
/// </summary>
public sealed partial class EditTimeline
{
    /// <summary>A dot is 9 across, takes a press 7 from its middle, sits 6 under the bar's top and never nearer than 5 to the bar's ends.</summary>
    const double FadeDot = 9, FadeReach = 7, FadeDrop = 6, FadeInset = 5;

    static readonly Brush FadeShade = Freeze(new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)));
    static readonly Pen FadeEdge = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 1));

    /// <summary>The fade held: its sound and which end.</summary>
    (Guid Sound, bool End)? _pressFade;

    /// <summary>The one chosen sound and its bar in Advanced's timeline.</summary>
    (SoundItem Sound, Rect Box)? ChosenSoundBar(TimelineLayout layout)
    {
        if (Shape != TimelineShape.Layers || _vm.SelectedItems is not [SoundItem sound])
            return null;
        int row = Enumerable.Range(0, layout.Rows.Count).FirstOrDefault(r => layout.Rows[r].Items.Contains(sound.Id), -1);
        if (row < 0)
            return null;
        var boxes = layout.Bars(row).Where(b => b.Bar.Item.Id == sound.Id).Select(b => b.Box).ToList();
        return boxes.Count == 0 || boxes[0].Width < 4 * FadeInset ? null : (sound, boxes[0]);
    }

    /// <summary>The chosen sound's two fade dots: the fade in's (where it ends), then the fade out's (where it starts).</summary>
    internal IReadOnlyList<(bool End, Point Centre)> FadeMarks(TimelineLayout layout)
    {
        if (ChosenSoundBar(layout) is not { } bar)
            return [];
        var (sound, box) = bar;
        double y = box.Top + FadeDrop, left = box.Left + FadeInset, right = box.Right - FadeInset;
        return
        [
            (false, new Point(Math.Clamp(layout.XOf(sound.Start + sound.FadeIn), left, right), y)),
            (true, new Point(Math.Clamp(layout.XOf(sound.End - sound.FadeOut), left, right), y)),
        ];
    }

    /// <summary>The fade dot under the pointer (the nearer of the two when both are in reach).</summary>
    (Guid Sound, bool End)? FadeAt(TimelineLayout layout, Point at)
    {
        if (ChosenSoundBar(layout) is not { } bar)
            return null;
        var sound = bar.Sound;
        var near = FadeMarks(layout).Where(m => Math.Abs(m.Centre.X - at.X) <= FadeReach && Math.Abs(m.Centre.Y - at.Y) <= FadeReach).ToList();
        return near.Count == 0 ? null : (sound.Id, near.MinBy(m => Math.Abs(m.Centre.X - at.X)).End);
    }

    /// <summary>The held dot follows the pointer: the fade in ends there, or the fade out starts there.</summary>
    void DragFade(TimelineLayout layout, (Guid Sound, bool End) fade, double x)
    {
        if (_vm.Project.Items.FirstOrDefault(i => i.Id == fade.Sound) is SoundItem sound)
            _vm.SetFade(sound.Id, fade.End, fade.End ? sound.End - layout.OutputAt(x) : layout.OutputAt(x) - sound.Start);
    }

    /// <summary>A sound bar's faded ends, shaded above the line its level follows (drawn inside the bar's own clip).</summary>
    void DrawFadeSlopes(DrawingContext dc, TimelineLayout layout, SoundItem sound, Rect box)
    {
        if (Shape != TimelineShape.Layers || (sound.FadeIn <= 0 && sound.FadeOut <= 0))
            return;
        var (rise, fall) = SoundFade.Fit(sound.End - sound.Start, sound.FadeIn, sound.FadeOut);
        if (sound.FadeIn > 0)
            Slope(new Point(layout.XOf(sound.Start), box.Bottom), new Point(layout.XOf(sound.Start + rise), box.Top), new Point(layout.XOf(sound.Start), box.Top));
        if (sound.FadeOut > 0)
            Slope(new Point(layout.XOf(sound.End), box.Bottom), new Point(layout.XOf(sound.End - fall), box.Top), new Point(layout.XOf(sound.End), box.Top));

        void Slope(Point silent, Point whole, Point corner)
        {
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(silent, true, true);
                g.LineTo(whole, true, false);
                g.LineTo(corner, true, false);
            }
            shape.Freeze();
            dc.DrawGeometry(FadeShade, null, shape);
            dc.DrawLine(FadeEdge, silent, whole);
        }
    }

    /// <summary>The chosen sound's two dots, white; the held one in the accent colour.</summary>
    void DrawFades(DrawingContext dc, TimelineLayout layout)
    {
        foreach (var (end, centre) in FadeMarks(layout))
            dc.DrawEllipse(_pressFade is { } held && held.End == end ? _accent : Brushes.White, KeyEdge, centre, FadeDot / 2, FadeDot / 2);
    }
}
