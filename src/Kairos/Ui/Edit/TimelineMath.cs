using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <param name="Start">Edit time (seconds of the edited clip).</param>
public sealed record ItemBar(EditItem Item, double Start, double End);

/// <summary>
/// The timeline's arithmetic: each item's bar. Items keep source times (they stay on the
/// content); the timeline shows the edited clip, so a bar is where its kept part plays. An added sound is on the edit's
/// own time: its bar is its time.
/// </summary>
public static class TimelineMath
{
    /// <summary>The shortest an item's time can be dragged to.</summary>
    public const double MinItemSeconds = 0.1;

    /// <summary><paramref name="t"/>, or the nearest mark when one is within <paramref name="tolerance"/>.</summary>
    public static double Snap(double t, IEnumerable<double> marks, double tolerance)
    {
        double best = t, distance = tolerance;
        foreach (double mark in marks)
            if (Math.Abs(mark - t) <= distance)
                (best, distance) = (mark, Math.Abs(mark - t));
        return best;
    }

    /// <summary>The move that brings whichever moving end comes nearest a mark onto it; <paramref name="delta"/> if none is near.</summary>
    public static double SnapDelta(IEnumerable<double> moving, double delta, IReadOnlyCollection<double> marks, double tolerance)
    {
        double best = delta, distance = tolerance;
        foreach (double end in moving)
            foreach (double mark in marks)
                if (Math.Abs(end + delta - mark) <= distance)
                    (best, distance) = (mark - end, Math.Abs(end + delta - mark));
        return best;
    }

    /// <summary>
    /// What a dragged bar snaps to: both ends of the edit, the cuts, the playhead, the other bars' ends and, with
    /// <paramref name="markers"/> (where their flags show), the markers whose moment plays.
    /// </summary>
    public static IReadOnlyCollection<double> SnapMarks(EditProject p, IReadOnlyCollection<EditItem> moving, double playhead, bool markers = true)
    {
        var marks = new List<double> { 0, p.OutputDuration, playhead };
        double at = 0;
        foreach (var (span, factor) in p.Pieces())
            marks.Add(at += span.Length / factor);
        if (markers)
            marks.AddRange(p.Markers.Where(p.Shows).Select(p.ToOutput));
        foreach (var bar in ItemBars(p))
            if (moving.All(m => m.Id != bar.Item.Id))
            {
                marks.Add(bar.Start);
                marks.Add(bar.End);
            }
        return marks;
    }

    /// <summary>One bar per item that shows in the edit, from where its first kept part plays to where its last ends.</summary>
    public static IReadOnlyList<ItemBar> ItemBars(EditProject p)
    {
        var bars = new List<ItemBar>();
        foreach (var item in p.Items)
        {
            if (item is SoundItem)
            {
                if (item.Start < p.OutputDuration)
                    bars.Add(new ItemBar(item, item.Start, Math.Min(item.End, p.OutputDuration)));
                continue;
            }
            var visible = p.Visible(item).ToList();
            if (visible.Count == 0)
                continue;
            var ends = visible.SelectMany(v => new[] { p.ToOutput(v.Start), p.ToOutput(v.End) }).ToList(); // backwards, its end plays first
            bars.Add(new ItemBar(item, ends.Min(), ends.Max()));
        }
        return bars;
    }

    /// <summary>The item with one end of its bar dragged to <paramref name="output"/> (written as source time; a sound's as edit time).</summary>
    public static EditItem WithBarEdge(EditProject p, EditItem item, bool start, double output)
    {
        output = Math.Clamp(output, 0, p.OutputDuration);
        if (item is SoundItem played)
        {
            double fileEnd = played.FileSeconds > 0 ? played.Start + played.FileSeconds - played.From : double.PositiveInfinity;
            return start ? played.StartingAt(Math.Min(output, played.End - MinItemSeconds))
                : played with { End = Math.Max(played.Start + MinItemSeconds, Math.Min(output, fileEnd)) };
        }
        double source = p.ToSource(output) ?? (start ? item.Start : item.End);
        if (item is VideoItem video) // its footage stays where it is: a later start skips into its file, its end stops with its file
            return start ? video.StartingAt(Math.Min(source, video.End - MinItemSeconds))
                : video with { End = Math.Max(video.Start + MinItemSeconds, Math.Min(source, video.FileSeconds > 0 ? video.Start + video.FileSeconds - video.From : double.PositiveInfinity)) };
        if (start && item is TextItem text)
            return TextWords.Restarted(text with { Start = Math.Min(source, text.End - MinItemSeconds) }, text.Start); // its words stay where they are said
        return start
            ? item with { Start = Math.Min(source, item.End - MinItemSeconds) }
            : item with { End = Math.Max(source, item.Start + MinItemSeconds) };
    }

    /// <summary>Where an item's time plays in the edit: a source moment's place, a sound's own time.</summary>
    static double OutputOf(EditProject p, EditItem item, double time) => item is SoundItem ? time : p.ToOutput(time);

    /// <summary>
    /// The same end of every item in <paramref name="items"/> moved by as much as <paramref name="hit"/>'s is dragged (its end
    /// to <paramref name="output"/>): several chosen bars lengthen or shorten together.
    /// </summary>
    public static IReadOnlyList<EditItem> WithBarEdges(EditProject p, IReadOnlyList<EditItem> items, EditItem hit, bool start, double output)
    {
        double delta = output - OutputOf(p, hit, start ? hit.Start : hit.End);
        return items.Select(i => WithBarEdge(p, i, start, OutputOf(p, i, start ? i.Start : i.End) + delta)).ToList();
    }

    /// <summary>
    /// The item moved <paramref name="deltaOutput"/> seconds along the edit, as long as before (in source time) and inside
    /// the clip; a sound along the edit's time, inside the edit.
    /// </summary>
    public static EditItem MoveBar(EditProject p, EditItem item, double deltaOutput)
    {
        double length = item.End - item.Start;
        if (item is SoundItem)
        {
            double at = Math.Clamp(item.Start + deltaOutput, 0, Math.Max(0, p.OutputDuration - length));
            return item with { Start = at, End = at + length };
        }
        double from = p.ToOutput(item.Start) + deltaOutput;
        double start = p.ToSource(Math.Clamp(from, 0, p.OutputDuration)) ?? item.Start;
        start = Math.Clamp(start, 0, Math.Max(0, p.Duration - length));
        return item with { Start = start, End = start + length };
    }

    /// <summary>The shortest a part can be trimmed to by dragging its ends.</summary>
    public const double MinPartSeconds = 0.1;

    /// <summary>Where a part's start or end is in the edit.</summary>
    public static double PartEdgeOutput(EditProject p, int part, bool start)
    {
        var pieces = p.Pieces();
        double at = 0;
        for (int i = 0; i < part; i++)
            at += pieces[i].Span.Length / pieces[i].Factor;
        return start ? at : at + pieces[part].Span.Length / pieces[part].Factor;
    }

    /// <summary>
    /// A part's start or end dragged <paramref name="deltaOutput"/> edit seconds (later is positive): it trims the part or brings
    /// back what was cut, up to the parts beside it in the clip, and what comes after follows. A still part holds shorter or
    /// longer. Items stay on their content.
    /// shortcut: parts are in source order (reordering needs one decode per part in the export), upgrade when reordering is built
    /// </summary>
    /// <param name="maxReversed">The longest a backwards part may grow (<see cref="ExportRules.MaxReverseSeconds"/>: its frames are
    /// all held in memory); one already longer only shrinks. Dragged out without it, a 10 s backwards part became 2 minutes
    /// and the save filled the PC's memory (review 2026-11-14).</param>
    public static EditProject WithPartEdge(EditProject p, int part, bool start, double deltaOutput, double maxReversed = double.PositiveInfinity)
    {
        var k = p.Kept[part];
        if (k.Hold > 0)
            return p.WithParts([part], s => s with { Hold = Math.Clamp(s.Hold + (start ? -deltaOutput : deltaOutput), ClipSpan.MinHold, ClipSpan.MaxHold) });
        double lower = Math.Min(k.Start, p.Kept.Where((o, i) => i != part && o.End <= k.Start).Select(o => o.End).DefaultIfEmpty(0).Max());
        double upper = Math.Max(k.End, p.Kept.Where((o, i) => i != part && o.Start >= k.End).Select(o => o.Start).DefaultIfEmpty(p.Duration).Min());
        if (k.Reversed)
        {
            double cap = Math.Max(maxReversed, k.Length);
            (lower, upper) = (Math.Max(lower, k.End - cap), Math.Min(upper, k.Start + cap));
        }
        // Backwards, the part's first picture is its source end, and later in the edit is earlier in the clip.
        // A part with a speed ramp too: its ramps keep their time, only the stretch at its own speed grows or shrinks.
        double ds = deltaOutput * k.Speed * (k.Reversed ? -1 : 1);
        return p.WithParts([part], s => start != k.Reversed
            ? s with { Start = Math.Clamp(s.Start + ds, lower, Math.Max(s.Start, s.End - MinPartSeconds)) }
            : s with { End = Math.Clamp(s.End + ds, Math.Min(s.End, s.Start + MinPartSeconds), upper) });
    }
}

