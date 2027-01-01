using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Chats kept below Nearby in the conversation list, and opened again at every sign-in.</summary>
    public sealed partial class MainViewModel
    {
        public static bool CanPinChat(ConversationViewModel conversation) =>
            conversation.Kind is ConversationKind.Direct or ConversationKind.Group;

        public void SetChatPinned(ConversationViewModel conversation, bool pinned)
        {
            if (CanPinChat(conversation) == false || conversation.IsPinned == pinned || _selfId == Guid.Empty)
            {
                return;
            }

            _settings.PinnedChats.RemoveAll(chat => IsPinOf(chat, conversation));
            if (pinned)
            {
                _settings.PinnedChats.Add(new PinnedChat(_selfId, conversation.Kind == ConversationKind.Group, conversation.TargetId, conversation.Title));
            }

            _settings.Save();
            conversation.IsPinned = pinned;
            var from = Conversations.IndexOf(conversation);
            if (from >= 0)
            {
                // Taking a row out to move it takes the selection with it
                var selected = SelectedConversation;
                Conversations.RemoveAt(from);
                Conversations.Insert(PlaceForConversation(conversation), conversation);
                SelectedConversation = selected;
            }

            DiagnosticsHub.Record("pinned-chat", "Pinned chats changed.", new { conversation.TargetId, pinned });
            Announcer.Announce(pinned ? $"{conversation.ShownTitle} pinned." : $"{conversation.ShownTitle} no longer pinned.", AnnouncementPriority.Polite);
        }

        /// <summary>Behind the last pinned one for a pinned chat, at the end for any other.</summary>
        private int PlaceForConversation(ConversationViewModel conversation)
        {
            return conversation.IsPinned
                ? 1 + Conversations.Skip(1).TakeWhile(static other => other.IsPinned).Count()
                : Conversations.Count;
        }

        /// <summary>Opens the pinned chats of the account that signed in; those of another account lose their mark.</summary>
        private void OpenPinnedChats()
        {
            foreach (var conversation in Conversations)
            {
                conversation.IsPinned = IsPinnedChat(conversation);
            }

            foreach (var chat in _settings.PinnedChats.Where(chat => chat.AccountId == _selfId).ToArray())
            {
                OpenRememberedChat(chat);
            }
        }

        private void OpenRememberedChat(PinnedChat chat)
        {
            if (chat.IsGroup)
            {
                GetOrCreateGroupConversation(chat.TargetId, select: false, chat.Title);
            }
            else
            {
                GetOrCreateDirectConversation(chat.TargetId, ResidentNameFor(chat.TargetId, chat.Title), select: false);
            }
        }

        private bool IsPinnedChat(ConversationViewModel conversation) =>
            CanPinChat(conversation) && _settings.PinnedChats.Any(chat => IsPinOf(chat, conversation));

        private bool IsPinOf(PinnedChat chat, ConversationViewModel conversation) =>
            chat.AccountId == _selfId && chat.TargetId == conversation.TargetId && chat.IsGroup == (conversation.Kind == ConversationKind.Group);
    }
}
