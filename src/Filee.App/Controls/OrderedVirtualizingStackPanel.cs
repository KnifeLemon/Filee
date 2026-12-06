// A virtualizing stack panel whose items a screen reader gets in the list's order. The panel lays out only the items
// on screen and reuses their places as the list scrolls, so its children are no longer in the list's order after a
// scroll; VoiceOver, Narrator and Orca would read them in that order.

using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace Filee.App.Controls;

/// <summary>A <see cref="VirtualizingStackPanel"/> that gives a screen reader its items in the list's order.</summary>
public sealed class OrderedVirtualizingStackPanel : VirtualizingStackPanel
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private int IndexOf(Control container) => ItemsControl?.IndexFromContainer(container) ?? -1;

    // None, as any panel's: a screen reader passes through it to the rows. A place reused for another item is removed
    // from the panel and added again, which has the children asked for again, in this order.
    private sealed class Peer(OrderedVirtualizingStackPanel owner) : NoneAutomationPeer(owner)
    {
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() =>
            base.GetChildrenCore() is { } children
                ? [.. children.OrderBy(child => child is ControlAutomationPeer { Owner: var c } && owner.IndexOf(c) is >= 0 and var index ? index : int.MaxValue)]
                : null;
    }
}
