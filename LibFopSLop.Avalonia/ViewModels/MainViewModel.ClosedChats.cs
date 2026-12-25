using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The chats the resident closed, to open them again with their lines. Kept in memory only.</summary>
    public sealed partial class MainViewModel
    {
        internal const int MostClosedChats = 10;

        // The one closed last is at the end
        private readonly List<(Guid AccountId, ConversationViewModel Conversation)> _closedChats = [];

        private void CloseChatToReopen(ConversationViewModel conversation)
        {
            CloseConversation(conversation);
            RememberClosedChat(conversation);
        }

        /// <summary>A conference is left when it is closed, so only chats with a resident or a group can come back.</summary>
        private void RememberClosedChat(ConversationViewModel conversation)
        {
            if (_selfId == Guid.Empty || CanPinChat(conversation) == false)
            {
                return;
            }

            _closedChats.Add((_selfId, conversation));
            if (_closedChats.Count > MostClosedChats)
            {
                _closedChats.RemoveAt(0);
            }

            ReopenChatCommand.RaiseCanExecuteChanged();
        }

        /// <summary>A chat that is open again, by a new message for example, is not opened a second time.</summary>
        private void ForgetClosedChat(ConversationViewModel conversation)
        {
            if (_closedChats.RemoveAll(chat => chat.Conversation.Kind == conversation.Kind && chat.Conversation.TargetId == conversation.TargetId) > 0)
            {
                ReopenChatCommand.RaiseCanExecuteChanged();
            }
        }

        private void ReopenClosedChat()
        {
            // The lines of another account are nobody's business here
            _closedChats.RemoveAll(chat => chat.AccountId != _selfId);
            if (_closedChats.Count == 0)
            {
                ReopenChatCommand.RaiseCanExecuteChanged();
                return;
            }

            var conversation = _closedChats[^1].Conversation;
            if (conversation.Kind == ConversationKind.Direct && RlvPermitsStartingConversation(conversation.TargetId, alreadyOpen: false) == false)
            {
                return;
            }

            AddConversation(conversation, select: true);
            if (conversation.Kind == ConversationKind.Direct)
            {
                ReleaseHeldMessages(conversation);
            }

            DiagnosticsHub.Record("open-chats", "A closed chat was opened again.", new { conversation.Title, lines = conversation.Messages.Count });
            if (conversation.Kind == ConversationKind.Group)
            {
                _ = OpenGroupChatByIdAsync(conversation.TargetId, conversation.Title);
            }
            else
            {
                OpenDirectMessage(conversation.TargetId, conversation.Title, isKnown: true);
            }
        }
    }
}
