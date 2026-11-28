using System.Windows;
using System.Windows.Media;
using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>The chosen bar's keys: a diamond at each keyed moment, pressed to go there, dragged to move it in time.</summary>
public sealed partial class EditTimeline
{
    /// <summary>A diamond is 9 across and takes a press 7 from its middle.</summary>
    const double KeySize = 9, KeyReach = 7;

    static readonly Pen KeyEdge = Freeze(new Pen(Brushes.White, 1.5));

    /// <summary>The key held: its item as it was when pressed, and the moment it had then.</summary>
    (EditItem Item, double At)? _pressKey;

    /// <summary>
    /// Where the one chosen bar's keys are in Advanced's timeline: one mark for each keyed moment (seconds after the item's
    /// start; several values keyed at one moment are one diamond), at the bar's middle; a moment that was cut out has none.
    /// </summary>
    internal IReadOnlyList<(double At, Point Centre)> KeyMarks(TimelineLayout layout)
    {
        if (Shape != TimelineShape.Layers || _vm.SelectedItems is not [{ Keys.Count: > 0 } item] || item is SoundItem)
            return [];
        int row = Enumerable.Range(0, layout.Rows.Count).FirstOrDefault(r => layout.Rows[r].Items.Contains(item.Id), -1);
        if (row < 0)
            return [];
        var boxes = layout.Bars(row).Where(b => b.Bar.Item.Id == item.Id).Select(b => b.Box).ToList();
        var marks = new List<(double, Point)>();
        foreach (double at in item.Keys.Select(k => k.At).Distinct())
        {
            double x = layout.XOf(_vm.Project.ToOutput(item.Start + at));
            foreach (var box in boxes)
                if (x >= box.Left - 0.5 && x <= box.Right + 0.5)
                {
                    marks.Add((at, new Point(x, box.Top + box.Height / 2)));
                    break;
                }
        }
        return marks;
    }

    /// <summary>The key mark under the pointer (the nearest of those in reach).</summary>
    (double At, Point Centre)? KeyAt(TimelineLayout layout, Point at)
    {
        var near = KeyMarks(layout).Where(m => Math.Abs(m.Centre.X - at.X) <= KeyReach && Math.Abs(m.Centre.Y - at.Y) <= KeyReach).ToList();
        return near.Count == 0 ? null : near.MinBy(m => Math.Abs(m.Centre.X - at.X));
    }

    /// <summary>The diamonds, white on the bar; the chosen one in the accent colour.</summary>
    void DrawKeys(DrawingContext dc, TimelineLayout layout)
    {
        foreach (var (at, centre) in KeyMarks(layout))
        {
            bool chosen = _vm.SelectedKey is { } key && Math.Abs(key.At - at) <= PoseKey.Near;
            dc.PushTransform(new RotateTransform(45, centre.X, centre.Y));
            dc.DrawRoundedRectangle(chosen ? _accent : Brushes.White, chosen ? KeyEdge : null, new Rect(centre.X - KeySize / 2, centre.Y - KeySize / 2, KeySize, KeySize), 1.5, 1.5);
            dc.Pop();
        }
    }
}
