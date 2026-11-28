using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Kairos.Ui;

/// <summary>
/// The Library's list of lines. While it glides, Windows' accessibility tree (UI Automation) is told nothing changed in it:
/// with any program on the PC listening to that tree (many do: Windows' own tools, overlays, helpers), WPF described every
/// element of every card again at each frame of the scroll: 200 of the 220 MB a 1.3 s scroll allocated on a test PC,
/// a garbage collection every 25 frames and frames dropped (2026-11-11). At rest the list is described in full again,
/// so a screen reader finds every card as before.
/// </summary>
public sealed class LibraryList : ItemsControl
{
    Peer? _peer;

    public LibraryList()
    {
        // While on screen only: a page made again (another language) leaves its old list behind.
        Loaded += (_, _) => LaterCard.Rested += Describe;
        Unloaded += (_, _) => LaterCard.Rested -= Describe;
    }

    void Describe() => _peer?.InvalidatePeer();

    protected override AutomationPeer OnCreateAutomationPeer() => _peer = new Peer(this);

    sealed class Peer(LibraryList list) : FrameworkElementAutomationPeer(list)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;

        protected override string GetClassNameCore() => nameof(LibraryList);

        protected override List<AutomationPeer>? GetChildrenCore() => LaterCard.Gliding > 0 ? null : base.GetChildrenCore();
    }
}

/// <summary>
/// The Library's lines, made only while on screen. A line still made past the screen's end, which the panel no longer measures,
/// keeps the width it was last measured at, and the panel lays every line out as wide as its widest: the window made smaller
/// (the editor's bigger window given back, or by hand), every line stayed as wide as the bigger window and its cards stood out
/// past the window's edge, measured for one width and laid out over another (owner, 2026-11-20). Such a line is measured
/// again at the panel's width first.
/// </summary>
public sealed class LibraryLines : VirtualizingStackPanel
{
    protected override System.Windows.Size MeasureOverride(System.Windows.Size constraint)
    {
        if (!double.IsInfinity(constraint.Width))
            foreach (System.Windows.UIElement line in InternalChildren)
                if (line.DesiredSize.Width > constraint.Width + 0.5)
                    line.Measure(new System.Windows.Size(constraint.Width, double.PositiveInfinity));
        return base.MeasureOverride(constraint);
    }
}
