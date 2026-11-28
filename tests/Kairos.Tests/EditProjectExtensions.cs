using Kairos.Engine.Edit;

namespace Kairos.Tests;

/// <summary>Handy edits for tests, built on the editor's own steps (the app cuts and sets speeds by part).</summary>
static class EditProjectExtensions
{
    /// <summary>Removes the part playing at <paramref name="output"/>; the last one stays.</summary>
    public static EditProject DeleteSegmentAt(this EditProject p, double output) =>
        p.PartAt(output) is >= 0 and var i ? p.WithoutParts([i]) : p;

    /// <summary>Plays edit time <paramref name="from"/>..<paramref name="to"/> at <paramref name="factor"/>: cut at both ends, the parts between sped up.</summary>
    public static EditProject SetSpeed(this EditProject p, double from, double to, double factor)
    {
        if (p.ToSource(from) is not { } a || p.ToSource(to) is not { } b || b - a < EditProject.MinPiece)
            return p;
        var split = p.SplitAt(from).SplitAt(to);
        var pieces = split.Pieces();
        var inside = new List<int>();
        double at = 0;
        for (int i = 0; i < pieces.Count; i++)
        {
            double end = at + pieces[i].Span.Length / pieces[i].Factor;
            if (at >= from - 1e-9 && end <= to + 1e-9)
                inside.Add(i);
            at = end;
        }
        return split.WithParts(inside, k => k with { Speed = factor });
    }
}
