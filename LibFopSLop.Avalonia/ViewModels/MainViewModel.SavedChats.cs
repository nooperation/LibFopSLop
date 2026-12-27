using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What is not to stay on this computer: chats that are not saved, and saved ones that are deleted.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>A conference is new every time, so there is nothing to remember it by.</summary>
        public bool CanKeepOutOfLog(ConversationViewModel conversation) =>
            _settings.LogChat && _selfId != Guid.Empty && conversation.Kind != ConversationKind.Conference;

        public bool IsChatSaved(ConversationViewModel conversation) =>
            conversation.Kind == ConversationKind.Conference || IsChatSaved(LogTargetOf(conversation));

        private bool IsChatSaved(Guid targetId) => _settings.UnsavedChats.Contains(new UnsavedChat(_selfId, targetId)) == false;

        private static Guid LogTargetOf(ConversationViewModel conversation) => conversation.IsNearby ? Guid.Empty : conversation.TargetId;

        public void SetChatSaved(ConversationViewModel conversation, bool saved)
        {
            if (CanKeepOutOfLog(conversation) == false || IsChatSaved(conversation) == saved)
            {
                return;
            }

            var chat = new UnsavedChat(_selfId, LogTargetOf(conversation));
            if (saved)
            {
                _settings.UnsavedChats.RemoveAll(other => other == chat);
            }
            else
            {
                _settings.UnsavedChats.Add(chat);
            }

            _settings.Save();
            DiagnosticsHub.Record("saved-chats", "What is saved changed.", new { chat.TargetId, saved });
            AddMessageTo(
                conversation,
                "System",
                Guid.Empty,
                saved
                    ? "From now on this chat is saved on this computer again."
                    : "From now on this chat is not saved on this computer. What is already saved stays; View > Read saved chats deletes it.",
                ChatMessageKind.System,
                markUnread: false,
                isOwn: false);
        }

        private void SaveChatLine(ConversationViewModel conversation, ChatMessage message)
        {
            if (IsChatSaved(conversation))
            {
                ChatLogService.Append(_settings, LogNameOf(conversation), message);
            }
        }

        /// <summary>Deletes the saved chats that are older than the user keeps them.</summary>
        private async Task DeleteOldChatsAsync()
        {
            if (_settings.KeepChatsDays <= 0)
            {
                return;
            }

            var folder = _settings.ResolvedChatLogDirectory;
            var first = DateOnly.FromDateTime(TrueTime.Now.LocalDateTime).AddDays(-_settings.KeepChatsDays);
            try
            {
                var files = await Task.Run(() => ChatLogLibrary.FilesBefore(folder, first)).ConfigureAwait(true);
                if (files.Count > 0)
                {
                    var left = await ChatLogService.DeleteAsync(files).ConfigureAwait(true);
                    DiagnosticsHub.Record("saved-chats", "Old chats deleted.", new { first, deleted = files.Count - left.Count, left = left.Count });
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("saved-chats", "Old chats could not be deleted.", new { error = exception.Message });
            }
        }

        /// <summary>
        /// Takes deleted chats out of the list of past conversations too, which says with whom and when.
        /// <paramref name="chat"/> is null for all of them.
        /// </summary>
        public async Task ForgetConversationsAsync(string folder, SavedChat? chat)
        {
            var path = Path.Combine(folder, ConversationLog.FileName);
            var key = chat is null ? null : ChatLogNames.Key(chat.Name);
            bool IsGone(ConversationLogEntry entry) => key is null || ChatLogNames.Key(ChatLogService.FileTitle(entry.HistoryFileName)) == key;
            if (string.Equals(path, _conversationLogPath, StringComparison.OrdinalIgnoreCase))
            {
                if (_conversationLog.RemoveWhere(IsGone))
                {
                    QueueConversationLogSave();
                }

                return;
            }

            await Task.Run(() => ConversationLog.RemoveFromFile(path, IsGone)).ConfigureAwait(true);
        }
    }
}
