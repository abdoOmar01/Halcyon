using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Halcyon.App.Controls;

/// <summary>
/// The glass panel of a flyout. A plain Border doesn't exist for screen readers, so its name would never be read when the
/// flyout opens and takes the keyboard.
/// </summary>
public sealed class FlyoutPanel : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(FlyoutPanel owner) : System.Windows.Automation.Peers.FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => nameof(FlyoutPanel);
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }
}
