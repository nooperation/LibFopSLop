using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace LibFopSLop.Phone;

/// <summary>What lies under a sheet cannot be tapped; a screen reader must not come to it either.</summary>
internal sealed class CoverablePanel : Panel
{
    private bool _isCovered;

    public bool IsCovered
    {
        get => _isCovered;
        set
        {
            if (_isCovered != value)
            {
                _isCovered = value;
                (ControlAutomationPeer.FromElement(this) as Peer)?.Refresh();
            }
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(CoverablePanel owner) : ControlAutomationPeer(owner)
    {
        public void Refresh() => InvalidateChildren();

        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => owner.IsCovered ? [] : base.GetChildrenCore();
    }
}
