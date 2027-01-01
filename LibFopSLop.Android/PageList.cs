using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace LibFopSLop.Phone;

/// <summary>A long list that makes only the rows that are seen; for a screen reader without the bar, as <see cref="PageScroller"/>.</summary>
internal sealed class PageList : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(PageList owner) : ListBoxAutomationPeer(owner)
    {
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => owner.Presenter is Control content ? [CreatePeerForElement(content)] : [];
    }
}
