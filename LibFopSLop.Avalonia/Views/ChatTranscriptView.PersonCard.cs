using Avalonia.Controls;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The card about whoever wrote a line, when the pointer rests on the name.</summary>
    public partial class ChatTranscriptView
    {
        private DispatcherTimer? _senderCardTimer;
        private ChatMessage? _hoveredSender;

        private void SetHoveredSender(ChatMessage? message)
        {
            if (ReferenceEquals(message, _hoveredSender))
            {
                return;
            }

            _senderCardTimer?.Stop();
            if (_hoveredSender is not null)
            {
                ToolTip.SetIsOpen(ChatTranscript, false);
                ToolTip.SetTip(ChatTranscript, null);
            }

            _hoveredSender = message;
            if (message is null)
            {
                return;
            }

            _senderCardTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(PersonCardTip.DelayMilliseconds), DispatcherPriority.Background, (_, _) =>
            {
                _senderCardTimer?.Stop();
                if (ReferenceEquals(message, _hoveredSender) && PersonCardTip.Create(message.ProfileAgentId, message.SenderLabel) is { } card)
                {
                    ToolTip.SetTip(ChatTranscript, card);
                    ToolTip.SetIsOpen(ChatTranscript, true);
                }
            });
            _senderCardTimer.Start();
        }

        /// <summary>For diagnostics: rests on the name of the last line with <paramref name="text"/> (empty leaves it).</summary>
        internal bool HoverSender(string text)
        {
            // The real pointer is somewhere else
            ToolTip.SetPlacement(ChatTranscript, text.Length == 0 ? PlacementMode.Pointer : PlacementMode.Center);
            SetHoveredSender(text.Length == 0 ? null : _transcriptSpans.LastOrDefault(span =>
                span.Message is { IsSenderInteractive: true, SenderKind: ChatSenderKind.Agent } && span.Message.Text.Contains(text, StringComparison.OrdinalIgnoreCase))?.Message);
            return _hoveredSender is not null;
        }

        internal bool IsCardOpen => ToolTip.GetIsOpen(ChatTranscript);
    }
}
