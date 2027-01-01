using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>A frame that is a row for a screen reader and says its automation name: the message read with the arrow keys, a tile of the gallery. A plain border does not exist for it.</summary>
    public sealed class SpokenFrame : Border
    {
        protected override Type StyleKeyOverride => typeof(Border);

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer(SpokenFrame owner) : ControlAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

            protected override string GetClassNameCore() => nameof(SpokenFrame);

            protected override bool IsContentElementCore() => true;

            protected override bool IsControlElementCore() => true;
        }
    }
}
