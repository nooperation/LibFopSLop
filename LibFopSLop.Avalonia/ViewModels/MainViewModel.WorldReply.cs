using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Answering an instant message from the chat bar of the world view. Whom the bar writes to is fixed when it opens and
    /// shown in it, so a message that arrives meanwhile cannot change who gets the answer.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private Guid _lastMessageFrom;
        private ConversationViewModel? _worldChatTarget;
        private string _worldNearbyDraft = string.Empty;

        /// <summary>The chat the bar over the world writes to.</summary>
        public ConversationViewModel WorldChatConversation => _worldChatTarget ?? _nearbyConversation;

        public bool IsWorldChatPrivate => _worldChatTarget is not null;

        public string WorldChatLabel => _worldChatTarget is { } target ? $"To {target.ShownTitle}" : "Nearby chat";

        public string WorldChatHint => _worldChatTarget is { } target ? $"Instant message to {target.ShownTitle}" : "Message nearby chat";

        /// <summary>The chat with whoever sent the latest instant message; null when nobody did.</summary>
        private ConversationViewModel? LatestMessageConversation()
        {
            return _lastMessageFrom == Guid.Empty
                ? null
                : Conversations.FirstOrDefault(conversation => conversation.Kind == ConversationKind.Direct && conversation.TargetId == _lastMessageFrom);
        }

        /// <summary>Opens the chat bar of the world view for an answer to the latest instant message. False when there is none.</summary>
        public bool OpenWorldReply()
        {
            if (IsConnected == false)
            {
                return false;
            }

            if (LatestMessageConversation() is not { } conversation)
            {
                AddSystemMessage("There is no instant message to answer.", ChatMessageKind.System);
                return false;
            }

            SetWorldChatTarget(conversation);
            WorldChatOpen = true;
            Announcer.Announce(WorldChatHint, AnnouncementPriority.Polite);
            return true;
        }

        private void SetWorldChatTarget(ConversationViewModel? target)
        {
            if (ReferenceEquals(_worldChatTarget, target))
            {
                return;
            }

            // What was written for one must not go to the other
            var written = WorldChatText;
            var previous = _worldChatTarget;
            WorldChatText = string.Empty;
            UntranslatedWorldChat = string.Empty;
            if (previous is null)
            {
                _worldNearbyDraft = written;
            }
            else
            {
                KeepUnsent(previous, written);
            }

            _worldChatTarget = target;
            if (target is null)
            {
                WorldChatText = _worldNearbyDraft;
                _worldNearbyDraft = string.Empty;
            }
            else if (ReferenceEquals(target, SelectedConversation) == false && target.Draft.Length > 0)
            {
                // Closing the bar puts it back
                WorldChatText = target.Draft;
                target.Draft = string.Empty;
            }

            OnPropertyChanged(nameof(WorldChatConversation));
            OnPropertyChanged(nameof(IsWorldChatPrivate));
            OnPropertyChanged(nameof(WorldChatLabel));
            OnPropertyChanged(nameof(WorldChatHint));
        }

        /// <summary>Puts a line that did not go out back where its chat is written, unless something else is there by now.</summary>
        private void KeepUnsent(ConversationViewModel conversation, string text)
        {
            if (text.Trim().Length == 0)
            {
                return;
            }

            if (ReferenceEquals(conversation, _nearbyConversation))
            {
                if (_worldChatTarget is null && WorldChatText.Length == 0)
                {
                    WorldChatText = text;
                }
            }
            else if (ReferenceEquals(conversation, SelectedConversation))
            {
                if (InputText.Length == 0)
                {
                    InputText = text;
                }
            }
            else if (conversation.Draft.Length == 0)
            {
                conversation.Draft = text;
            }
        }
    }
}
