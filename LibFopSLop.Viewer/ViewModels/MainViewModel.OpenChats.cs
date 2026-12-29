using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The chats each account has open, to open them again at the next sign-in (ReopenChats). Nothing is kept while that is
    /// off. Noted one by one as they open and close: the list on screen can still hold chats of the account before.
    /// </summary>
    public sealed partial class MainViewModel
    {
        internal const int MostOpenChats = 40;

        private void NoteChatOpened(ConversationViewModel conversation)
        {
            if (_settings.ReopenChats == false || _selfId == Guid.Empty || CanPinChat(conversation) == false)
            {
                return;
            }

            var chat = new PinnedChat(_selfId, conversation.Kind == ConversationKind.Group, conversation.TargetId, conversation.Title);
            if (OpenChatList.Add(_settings.OpenChats, chat, MostOpenChats))
            {
                _settings.Save();
            }
        }

        private void NoteChatClosed(ConversationViewModel conversation)
        {
            if (_settings.OpenChats.RemoveAll(chat => IsPinOf(chat, conversation)) > 0)
            {
                _settings.Save();
            }
        }

        private void ReopenLastChats()
        {
            if (_settings.ReopenChats == false)
            {
                return;
            }

            var chats = _settings.OpenChats.Where(chat => chat.AccountId == _selfId).ToArray();
            foreach (var chat in chats)
            {
                OpenRememberedChat(chat);
            }

            DiagnosticsHub.Record("open-chats", "Chats of the last session opened.", new { count = chats.Length });
        }

        /// <summary>Starts or ends the notes when the preference changes.</summary>
        private void ApplyReopenChats()
        {
            if (_settings.ReopenChats == false)
            {
                if (_settings.OpenChats.Count > 0)
                {
                    _settings.OpenChats.Clear();
                    _settings.Save();
                }

                return;
            }

            foreach (var conversation in Conversations.ToArray())
            {
                NoteChatOpened(conversation);
            }
        }
    }
}
