using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Halcyon.App.Controls;

/// <summary>
/// An ItemsControl whose rows screen readers see as the buttons and texts in them. WPF's own puts an element around each,
/// named after the item's ToString() (a whole record, for a bookmark), and keeps old buttons there after the list is refilled.
/// </summary>
public sealed class PlainItems : ItemsControl
{
    public PlainItems() => Focusable = false;

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(PlainItems owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => nameof(PlainItems);
    }
}
