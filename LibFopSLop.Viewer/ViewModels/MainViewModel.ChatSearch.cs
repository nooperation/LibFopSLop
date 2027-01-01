using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Finds chats again: closed ones by who they were with, and all of them by what was said.</summary>
    public sealed partial class MainViewModel
    {
        private const int MostSavedFinds = 100;

        public async Task<SavedMessageFinds> FindSavedMessagesAsync(string wanted, CancellationToken token)
        {
            // What was said just now too
            await ChatLogService.FlushAsync().ConfigureAwait(true);
            var folder = _settings.ResolvedChatLogDirectory;
            return await Task.Run(() => SavedMessages.Find(folder, wanted, MostSavedFinds, token), token).ConfigureAwait(true);
        }

        /// <summary>A day of a saved chat, and the days it has.</summary>
        public async Task<(IReadOnlyList<SavedMessage> Messages, IReadOnlyList<DateOnly> Days)> ReadSavedDayAsync(string chat, DateOnly day)
        {
            await ChatLogService.FlushAsync().ConfigureAwait(true);
            var folder = _settings.ResolvedChatLogDirectory;
            return await Task.Run(() => (SavedMessages.ReadDay(folder, chat, day), SavedMessages.DaysOf(folder, chat))).ConfigureAwait(true);
        }

        /// <summary>Chats of before that are not open and can be opened, the newest first. A conference that was left is gone.</summary>
        public IReadOnlyList<ConversationLogEntry> ListEarlierChats() =>
        [
            .. _conversationLog.Snapshot()
                .Where(entry => entry.Type switch
                {
                    ConversationLogType.Direct => RlvHidesName(entry.ParticipantId) == false,
                    ConversationLogType.Group => Groups.Any(group => group.GroupId == entry.ParticipantId),
                    _ => false,
                })
                .Where(entry => Conversations.Any(chat => chat.TargetId == entry.ParticipantId) == false)
                .OrderByDescending(static entry => entry.Time),
        ];

        /// <summary>The open chat that was saved under this name, or the earlier one to open again.</summary>
        public (ConversationViewModel? Open, ConversationLogEntry? Earlier) FindSavedChat(string name)
        {
            var key = ChatLogNames.Key(name);
            return Conversations.FirstOrDefault(chat => ChatLogNames.Key(ChatLogService.FileTitle(LogNameOf(chat))) == key) is { } open
                ? (open, null)
                : (null, ListEarlierChats().FirstOrDefault(entry => ChatLogNames.Key(ChatLogService.FileTitle(entry.HistoryFileName)) == key));
        }
    }
}
