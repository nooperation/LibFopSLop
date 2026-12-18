using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private readonly ConversationLog _conversationLog = new();
        private string? _conversationLogPath;
        private int _conversationLogSaveQueued;

        /// <summary>Delay that batches conversation-log writes; a busy group advances its row on every line.</summary>
        private static readonly TimeSpan ConversationLogSaveDelay = TimeSpan.FromSeconds(5);

        /// <summary>CL2: past IM, group and conference conversations (LLConversationLog); empty while logging is off.</summary>
        public ConversationLog ConversationLog => _conversationLog;

        public bool ConversationLogEnabled => _settings.LogChat;

        public event EventHandler? ConversationLogRequested;

        private void RequestConversationLog()
        {
            ConversationLogRequested?.Invoke(this, EventArgs.Empty);
        }

        private static long UnixNow => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        /// <summary>Reads the account's conversation.log after login (thread pool); rewrites it when stale rows were purged.</summary>
        private async Task LoadConversationLogAsync()
        {
            _conversationLog.Clear();
            _conversationLogPath = null;
            if (_settings.LogChat == false)
            {
                return;
            }

            var path = Path.Combine(_settings.ResolvedChatLogDirectory, ConversationLog.FileName);
            _conversationLogPath = path;
            var now = UnixNow;
            try
            {
                var purged = await Task.Run(() => File.Exists(path) && _conversationLog.Load(File.ReadLines(path), now)).ConfigureAwait(true);
                if (purged)
                {
                    QueueConversationLogSave();
                }

                DiagnosticsHub.Record("conversation-log", "Conversation log loaded.", new { rows = _conversationLog.Count, purged });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("conversation-log", "Conversation log unavailable.", new { error = exception.Message });
            }
        }

        /// <summary>LLConversationLog::logConversation for a message in an IM, group or conference session.</summary>
        private void TouchConversationLog(ConversationViewModel conversation)
        {
            if (conversation.Kind == ConversationKind.Nearby || _conversationLogPath is null || _settings.LogChat == false)
            {
                return;
            }

            var (type, sessionId, participantId) = conversation.Kind switch
            {
                ConversationKind.Direct => (ConversationLogType.Direct, ConversationLog.DirectSessionId(_selfId, conversation.TargetId), conversation.TargetId),
                ConversationKind.Group => (ConversationLogType.Group, conversation.TargetId, conversation.TargetId),
                _ => (ConversationLogType.AdHoc, conversation.TargetId, Guid.Empty),
            };
            if (_conversationLog.Touch(type, sessionId, participantId, conversation.Title, conversation.Title, UnixNow) == true)
            {
                QueueConversationLogSave();
            }
        }

        private void QueueConversationLogSave()
        {
            if (Interlocked.Exchange(ref _conversationLogSaveQueued, 1) == 0)
            {
                _ = SaveConversationLogSoonAsync();
            }
        }

        private async Task SaveConversationLogSoonAsync()
        {
            try
            {
                await Task.Delay(ConversationLogSaveDelay).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _conversationLogSaveQueued, 0);
            }

            SaveConversationLogNow();
        }

        /// <summary>Writes the log now (shutdown, or the debounced save). Safe from any thread.</summary>
        public void SaveConversationLogNow()
        {
            if (_conversationLogPath is not { } path || _settings.LogChat == false)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + ".tmp";
                File.WriteAllText(temporary, _conversationLog.Serialize());
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("conversation-log", "Conversation log save failed.", new { error = exception.Message });
            }
        }

        /// <summary>Opens the row's conversation: IM the resident, rejoin the group, or select a live conference.</summary>
        public async Task OpenLoggedConversationAsync(ConversationLogEntry entry)
        {
            switch (entry.Type)
            {
                case ConversationLogType.Direct:
                    OpenDirectMessage(entry.ParticipantId, entry.Name);
                    break;
                case ConversationLogType.Group:
                    await OpenGroupChatByIdAsync(entry.ParticipantId, entry.Name).ConfigureAwait(true);
                    break;
                default:
                    var conference = Conversations.FirstOrDefault(conversation =>
                        conversation.Kind == ConversationKind.Conference && conversation.TargetId == entry.SessionId);
                    if (conference is not null)
                    {
                        SelectedConversation = conference;
                    }

                    break;
            }
        }

        /// <summary>The tail of the row's newest transcript (LOG_RECALL_SIZE), oldest line first; read on the thread pool.</summary>
        public Task<string> ReadLoggedTranscriptAsync(ConversationLogEntry entry)
        {
            var history = entry.HistoryFileName;
            return Task.Run(() =>
            {
                var lines = ChatLogService.ReadRecentHistory(_settings, history);
                return lines.Count == 0
                    ? "No transcript is saved for this conversation."
                    : string.Join(Environment.NewLine, lines.Select(line => line.Text));
            });
        }

        public void RemoveLoggedConversation(ConversationLogEntry entry)
        {
            if (_conversationLog.Remove(entry.SessionId))
            {
                QueueConversationLogSave();
            }
        }

        public void ClearConversationLog()
        {
            _conversationLog.Clear();
            QueueConversationLogSave();
        }
    }
}
