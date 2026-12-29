using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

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

        /// <summary>The residents whose messages are hidden. Empty while signed out, as the list is not known then.</summary>
        internal IReadOnlySet<Guid> BlockedResidents()
        {
            return State == SessionState.Connected && Client is { } client
                ? client.Chat.AppliedServerMutes.Where(entry => entry.Type == ObjectMuteType.Agent && client.Chat.IsMuted(entry.Id)).Select(static entry => entry.Id).ToHashSet()
                : new HashSet<Guid>();
        }

        private void RequestConversationLog()
        {
            ConversationLogRequested?.Invoke(this, EventArgs.Empty);
        }

        private static long UnixNow => TrueTime.UtcNow.ToUnixTimeSeconds();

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
                var oldest = now - _settings.KeepChatsDays * 86400L;
                if (_settings.KeepChatsDays > 0)
                {
                    purged |= _conversationLog.RemoveWhere(entry => entry.Time < oldest);
                }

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
            if (conversation.Kind == ConversationKind.Nearby || _conversationLogPath is null || _settings.LogChat == false || IsChatSaved(conversation) == false)
            {
                return;
            }

            var (type, sessionId, participantId) = conversation.Kind switch
            {
                ConversationKind.Direct => (ConversationLogType.Direct, ConversationLog.DirectSessionId(_selfId, conversation.TargetId), conversation.TargetId),
                ConversationKind.Group => (ConversationLogType.Group, conversation.TargetId, conversation.TargetId),
                _ => (ConversationLogType.AdHoc, conversation.TargetId, Guid.Empty),
            };
            if (_conversationLog.Touch(type, sessionId, participantId, conversation.Title, LogNameOf(conversation), UnixNow) == true)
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
                OwnFiles.Write(path, _conversationLog.Serialize());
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
                    OpenDirectMessage(entry.ParticipantId, entry.Name, isKnown: true);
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

        /// <summary>The title of the conversation's transcript: the account name for a resident, else the title it has.</summary>
        private string LogNameOf(ConversationViewModel conversation)
        {
            if (conversation.Kind != ConversationKind.Direct)
            {
                return conversation.Title;
            }

            if (conversation.LogName is null && IsConnected && _session.Client?.Names.FindCachedAgentName(conversation.TargetId) is { FullName.Length: > 0 } known)
            {
                conversation.LogName = ChatLogNames.ForAccount(known.FullName);
            }

            return conversation.LogName ?? ChatLogNames.ForTitle(conversation.Title);
        }

        /// <summary>The same for somebody without an open chat. <paramref name="accountName"/> is the name a message came with.</summary>
        private string LogNameOf(Guid agentId, string accountName, string title)
        {
            var known = _session.Client?.Names.FindCachedAgentName(agentId)?.FullName;
            var name = string.IsNullOrWhiteSpace(known) ? accountName : known;
            return string.IsNullOrWhiteSpace(name) ? ChatLogNames.ForTitle(title) : ChatLogNames.ForAccount(name);
        }

        /// <summary>Asks for the account name, which <see cref="LogNameOf"/> then finds in the cache.</summary>
        private async Task ResolveLogNameAsync(Guid agentId)
        {
            if (_session.Client is { } client && IsConnected && client.Names.FindCachedAgentName(agentId) is null)
            {
                await AccountNameAsync(client, agentId, string.Empty).ConfigureAwait(true);
            }
        }

        /// <summary>The last lines of the row's transcripts (LOG_RECALL_SIZE), oldest first, with a line for each day; read on the thread pool.</summary>
        public Task<string> ReadLoggedTranscriptAsync(ConversationLogEntry entry)
        {
            var folder = _settings.ResolvedChatLogDirectory;
            var history = entry.HistoryFileName;
            var isDirect = entry.Type == ConversationLogType.Direct;
            var account = isDirect && IsConnected ? _session.Client?.Names.FindCachedAgentName(entry.ParticipantId)?.FullName : null;
            account ??= ChatLogNames.ForTitle(history);
            return Task.Run(() =>
            {
                var lines = ChatLogService.ReadTranscript(
                    folder,
                    title => isDirect ? ChatLogNames.IsOf(title, account) : ChatLogService.IsSameTitle(title, history));
                return lines.Count == 0
                    ? "No transcript is saved for this conversation."
                    : string.Join(
                        Environment.NewLine,
                        lines.GroupBy(line => line.Timestamp.Date).SelectMany(day => day.Select(line => line.Text).Prepend($"— {day.Key:D} —")));
            });
        }

        /// <summary>Copies the chats another viewer saved, and the rows of its conversation log, to this account's log folder.</summary>
        public async Task<ChatLogImportResult> ImportChatLogsAsync(string source, IProgress<(int Done, int All)> progress, CancellationToken token)
        {
            var target = _settings.ResolvedChatLogDirectory;
            var nearby = _nearbyConversation.Title;
            var logPath = Path.Combine(source, ConversationLog.FileName);
            var now = UnixNow;
            var known = Groups.Select(group => group.Name).ToList();
            var rows = await Task.Run(() => ReadConversationRows(logPath, now), token).ConfigureAwait(true);
            known.AddRange(rows.Where(row => row.Type == ConversationLogType.Group).Select(row => row.Name));
            var result = await Task.Run(() => ChatLogImport.RunAsync(source, target, nearby, known, progress, token), token).ConfigureAwait(true);
            var added = 0;
            if (_conversationLogPath is not null)
            {
                foreach (var row in rows)
                {
                    var title = ChatLogImport.TitleOf(row.HistoryFileName, nearby, known);
                    added += _conversationLog.Touch(row.Type, row.SessionId, row.ParticipantId, row.Name, title, row.Time) ? 1 : 0;
                }

                if (added > 0)
                {
                    QueueConversationLogSave();
                }
            }

            DiagnosticsHub.Record("chat-import", "Chats of another viewer copied.", new { result.Files, result.Added, result.Known, result.Undated, unread = result.Unread.Count, rows = added });
            return result;
        }

        private static List<ConversationLogEntry> ReadConversationRows(string path, long now)
        {
            var log = new ConversationLog();
            try
            {
                if (File.Exists(path))
                {
                    log.Load(File.ReadLines(path), now);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The chats can be copied without it
            }

            return log.Snapshot();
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
