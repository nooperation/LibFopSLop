using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>The frame around the message that is read with the arrow keys. A plain border does not exist for a screen reader.</summary>
    public sealed class MessageReader : Border
    {
        protected override Type StyleKeyOverride => typeof(Border);

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer(MessageReader owner) : ControlAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

            protected override string GetClassNameCore() => nameof(MessageReader);

            protected override bool IsContentElementCore() => true;

            protected override bool IsControlElementCore() => true;
        }
    }
}
