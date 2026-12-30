using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace LibFopSLop.Phone;

/// <summary>A screen reader scrolls by itself; the small buttons in the bar would only be stops on its way.</summary>
internal sealed class PageScroller : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ScrollViewer owner) : ScrollViewerAutomationPeer(owner)
    {
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => owner.Presenter is Control content ? [CreatePeerForElement(content)] : [];
    }
}
