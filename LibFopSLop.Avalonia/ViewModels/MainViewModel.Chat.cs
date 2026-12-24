using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol.Wire;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private DateTimeOffset _nextTypingSignal = DateTimeOffset.MinValue;
        private DateTimeOffset _typingStopAt = DateTimeOffset.MinValue;
        private bool _typingSent;
        // sLastSpecialChatChannel: the viewer's session-local channel reused by the "//text" form.
        private int _lastSpecialChatChannel;
        private ConversationViewModel? _typingConversation;
        private string _worldChatText = string.Empty;
        private bool _worldChatOpen;
        private readonly Dictionary<Guid, string> _conferenceTitles = new();
        private readonly Dictionary<Guid, Guid> _groupChatSessionIds = [];

        private sealed class ChatBubbleState
        {
            public string Text = string.Empty;
            public DateTimeOffset UpdatedAt;
            public DateTimeOffset TypingUntil;
        }

        private readonly Dictionary<Guid, ChatBubbleState> _chatBubbles = [];
        private readonly List<Guid> _chatBubblePruneIds = [];
        private WorldAvatarChatBubbleDirectory _chatBubbleDirectory = WorldAvatarChatBubbleDirectory.Empty;
        private DispatcherTimer? _chatBubbleTimer;

        /// <summary>Immutable nearby-chat bubble snapshot the 3D viewport draws under name tags.</summary>
        public WorldAvatarChatBubbleDirectory ChatBubbleDirectory => _chatBubbleDirectory;

        /// <summary>
        /// Appends a nearby-chat utterance to an avatar's bubble (LLVOAvatar::addChat). Public so the
        /// diagnostics <c>chatBubble</c> action can inject one for a live A/B capture.
        /// </summary>
        public void AddChatBubble(Guid avatarId, string text, bool whisper = false, bool shout = false)
        {
            if (avatarId == Guid.Empty || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            EnsureChatBubbleTimer();
            var now = DateTimeOffset.UtcNow;
            if (_chatBubbles.TryGetValue(avatarId, out var state) == false)
            {
                state = new ChatBubbleState();
                _chatBubbles[avatarId] = state;
            }

            state.Text = WorldAvatarChatBubbleText.Append(state.Text, WorldAvatarChatBubbleText.FormatLine(text, whisper, shout));
            state.UpdatedAt = now;
            RefreshChatBubbleDirectory();
        }

        private void SetChatBubbleTyping(Guid avatarId, bool typing)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            if (typing)
            {
                EnsureChatBubbleTimer();
                var now = DateTimeOffset.UtcNow;
                if (_chatBubbles.TryGetValue(avatarId, out var state) == false)
                {
                    state = new ChatBubbleState { UpdatedAt = now };
                    _chatBubbles[avatarId] = state;
                }

                state.TypingUntil = now.AddSeconds(WorldAvatarChatBubbleText.TypingSeconds);
                RefreshChatBubbleDirectory();
                return;
            }

            if (_chatBubbles.TryGetValue(avatarId, out var existing) && existing.TypingUntil != default)
            {
                existing.TypingUntil = default;
                RefreshChatBubbleDirectory();
            }
        }

        private void EnsureChatBubbleTimer()
        {
            if (_chatBubbleTimer is not null)
            {
                return;
            }

            _chatBubbleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _chatBubbleTimer.Tick += (_, _) => PruneChatBubbles();
            _chatBubbleTimer.Start();
        }

        private void PruneChatBubbles()
        {
            var now = DateTimeOffset.UtcNow;
            _chatBubblePruneIds.Clear();
            var changed = false;
            foreach (var pair in _chatBubbles)
            {
                var expired = now - pair.Value.UpdatedAt > TimeSpan.FromSeconds(WorldAvatarChatBubbleText.BubbleChatSeconds);
                var typingExpired = pair.Value.TypingUntil != default && pair.Value.TypingUntil <= now;
                if (expired && typingExpired == true)
                {
                    _chatBubblePruneIds.Add(pair.Key);
                }
                else if (typingExpired)
                {
                    pair.Value.TypingUntil = default;
                    changed = true;
                }
            }

            foreach (var avatarId in _chatBubblePruneIds)
            {
                _chatBubbles.Remove(avatarId);
                changed = true;
            }

            if (_chatBubbles.Count == 0 && _chatBubbleTimer is not null)
            {
                _chatBubbleTimer.Stop();
                _chatBubbleTimer = null;
            }

            if (changed)
            {
                RefreshChatBubbleDirectory();
            }
        }

        private void RefreshChatBubbleDirectory()
        {
            var now = DateTimeOffset.UtcNow;
            var entries = new List<KeyValuePair<Guid, WorldAvatarChatBubble>>(_settings.WorldUseChatBubbles ? _chatBubbles.Count : 0);
            foreach (var pair in _chatBubbles)
            {
                if (_settings.WorldUseChatBubbles == false)
                {
                    break;
                }

                var typing = pair.Value.TypingUntil > now;
                var text = pair.Value.Text;
                if (typing)
                {
                    text = text.Length == 0 ? "..." : text + "\n...";
                }

                if (text.Length > 0)
                {
                    entries.Add(new KeyValuePair<Guid, WorldAvatarChatBubble>(
                        pair.Key,
                        new WorldAvatarChatBubble(text, pair.Value.UpdatedAt, typing)));
                }
            }

            var next = WorldAvatarChatBubbleDirectory.Create(_chatBubbleDirectory, entries);
            if (ReferenceEquals(next, _chatBubbleDirectory))
            {
                return;
            }

            _chatBubbleDirectory = next;
            OnPropertyChanged(nameof(ChatBubbleDirectory));
        }

        /// <summary>
        /// Diagnostics: sends one nearby chat line through the composer's own send path, including the
        /// gesture chat-trigger rewrite, so the GUI input path is testable without UI automation.
        /// </summary>
        public async Task SendNearbyChatFromComposerAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            SelectedConversation = _nearbyConversation;
            InputText = text;
            await SendCurrentAsync().ConfigureAwait(true);
        }

        /// <summary>Diagnostics: types a line into an open conversation (by target id) and sends it as the composer would.</summary>
        public async Task<bool> SendToConversationAsync(Guid targetId, string text)
        {
            var conversation = Conversations.FirstOrDefault(candidate => candidate.TargetId == targetId);
            if (conversation is null || string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            SelectedConversation = conversation;
            InputText = text;
            await SendCurrentAsync().ConfigureAwait(true);
            return true;
        }

        /// <summary>
        /// Text in the World tab's bottom nearby-chat bar. Bound two-way so the bar keeps its own draft
        /// instead of borrowing the main Chat composer.
        /// </summary>
        public string WorldChatText
        {
            get => _worldChatText;
            set
            {
                if (SetProperty(ref _worldChatText, value))
                {
                    OnPropertyChanged(nameof(CanSendWorldChat));
                    QueueTypingSignal(value, _nearbyConversation);
                }
            }
        }

        public bool CanSendWorldChat => IsConnected && !string.IsNullOrWhiteSpace(WorldChatText);

        /// <summary>
        /// Whether the World tab's bottom chat bar is revealed. The bar stays hidden so the 3D view
        /// keeps the full height; Enter in the world reveals and focuses it, and a send hides it again.
        /// </summary>
        public bool WorldChatOpen
        {
            get => _worldChatOpen;
            set
            {
                // onChatBoxFocusLost / stopChat: closing the bar ends the typing animation.
                if (SetProperty(ref _worldChatOpen, value) && value == false && ReferenceEquals(_typingConversation, _nearbyConversation))
                {
                    _ = StopTypingAsync();
                }
            }
        }

        /// <summary>
        /// Sends the World bar's text as nearby chat through the same channel/gesture/command path as
        /// the main composer, without disturbing the selected conversation or its draft.
        /// </summary>
        public async Task SendWorldChatAsync()
        {
            var text = WorldChatText.Trim();
            if (text.Length == 0 || IsConnected == false)
            {
                return;
            }

            WorldChatText = string.Empty;
            // A send consumes the line, so the bar folds away again and the viewport gets the height
            // back; the shell moves focus out of the now-hidden text box.
            WorldChatOpen = false;
            var previousInput = InputText;
            var previousConversation = SelectedConversation;
            try
            {
                // SendCurrentAsync resolves the nearby branch from the selected conversation; the
                // draft and selection are restored below so the bar is side-effect free.
                SelectedConversation = _nearbyConversation;
                SetInputWithoutTyping(text);
                await SendCurrentAsync().ConfigureAwait(true);
            }
            finally
            {
                SelectedConversation = previousConversation;
                SetInputWithoutTyping(previousInput);
            }
        }

        /// <summary>
        /// Diagnostics: a snapshot of the open conversation list and each conversation's most recent
        /// messages, drafts, unread counts and typing text. AI agents use this to verify the chat UI path
        /// (gesture-trigger rewrites, local commands, typing indicators) without UI automation.
        /// </summary>
        public object CaptureChatDiagnostics(int messageCount)
        {
            var count = Math.Clamp(messageCount, 1, 200);
            return new
            {
                selected = SelectedConversation is { } selected
                    ? new { kind = selected.Kind.ToString(), selected.Title, targetId = selected.TargetId }
                    : null,
                conversations = Conversations.Select(conversation => new
                {
                    kind = conversation.Kind.ToString(),
                    title = conversation.Title,
                    targetId = conversation.TargetId,
                    unread = conversation.UnreadCount,
                    draft = conversation.Draft,
                    typingText = conversation.TypingText,
                    messages = conversation.Messages
                        .TakeLast(count)
                        .Select(message => new
                        {
                            timestamp = message.Timestamp,
                            sender = message.SenderName,
                            senderId = message.SenderId,
                            kind = message.Kind.ToString(),
                            isOwn = message.IsOwn,
                            text = message.Text,
                        })
                        .ToArray(),
                }).ToArray(),
            };
        }

        private async Task SendCurrentAsync()
        {
            var text = InputText.Trim();
            if (text.Length == 0 || !IsConnected)
            {
                return;
            }

            var conversation = SelectedConversation ?? _nearbyConversation;
            var channel = 0;
            // The official strips a leading special channel number before any trigger
            // (LLFloaterIMNearbyChat::sendChat, llfloaterimnearbychat.cpp:687), and only channel-zero
            // text runs the gesture trigger and chat-type triggers.
            var gestureTriggered = false;
            if (conversation.Kind == ConversationKind.Nearby)
            {
                text = ChatChannelParser.Strip(text, ref _lastSpecialChatChannel, out channel);
                if (text.Length == 0)
                {
                    conversation.Draft = string.Empty;
                    InputText = string.Empty;
                    return;
                }

                if (channel == 0)
                {
                    var gestureMatch = ApplyGestureTrigger(text);
                    if (gestureMatch.Found)
                    {
                        gestureTriggered = true;
                        text = gestureMatch.Text;
                        if (text.Length == 0)
                        {
                            conversation.Draft = string.Empty;
                            InputText = string.Empty;
                            return;
                        }
                    }
                }
                else
                {
                    DiagnosticsHub.Record("chat", "Nearby chat sent on a special channel.", new { channel, text });
                }
            }

            if (gestureTriggered == false && channel == 0 && await TryHandleLocalCommandAsync(text).ConfigureAwait(true))
            {
                InputText = string.Empty;
                return;
            }

            // Emoji text activation triggers (e.g. ":)" -> 😊, ":smile:" -> 😄). Applied after the
            // channel and gesture/command parsing so "/123 :)" speaks the emoji on channel 123.
            text = EmojiShortcodes.Replace(text);

            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            var token = _sessionLifetime.Token;
            await StopTypingAsync().ConfigureAwait(true);
            try
            {
                var kind = ChatMessageKind.Nearby;
                switch (conversation.Kind)
                {
                    case ConversationKind.Nearby:
                        await client.Chat.SendNearbyAsync(text, NearbyChatKind.Normal, channel, token).ConfigureAwait(true);
                        break;
                    case ConversationKind.Direct:
                        await client.Chat.SendDirectAsync(conversation.TargetId, text, token).ConfigureAwait(true);
                        kind = ChatMessageKind.Direct;
                        break;
                    case ConversationKind.Group:
                        await client.Groups.SendChatAsync(conversation.TargetId, text, token).ConfigureAwait(true);
                        kind = ChatMessageKind.Group;
                        break;
                    case ConversationKind.Conference:
                        await client.Chat.SendConferenceMessageAsync(conversation.TargetId, text, token).ConfigureAwait(true);
                        kind = ChatMessageKind.Conference;
                        break;
                }

                // Nearby chat is echoed as the RLV restrictions sent it; redirected chat is not echoed at all
                var echo = conversation.Kind == ConversationKind.Nearby ? RlvEchoForNearbyChat(text, NearbyChatKind.Normal, channel) : text;
                if (echo is { Length: > 0 })
                {
                    AddOwnMessage(conversation, echo, kind);
                    RecordUsedEmojis(echo);
                }

                conversation.Draft = string.Empty;
                InputText = string.Empty;
            }
            catch (Exception exception)
            {
                var message = ErrorText.Describe(exception);
                AddMessageTo(conversation, "System", Guid.Empty, message, ChatMessageKind.Error, markUnread: false, isOwn: false);
                StatusDetail = message;
                Announcer.Announce(message, AnnouncementPriority.Assertive);
            }
        }

        private void AddOwnMessage(ConversationViewModel conversation, string text, ChatMessageKind kind)
        {
            var message = ChatMessage.Create(
                DateTimeOffset.Now,
                _selfId,
                SelfName,
                text,
                kind,
                isOwn: true,
                _settings,
                conversation.Title);
            conversation.AddMessage(message, markUnread: false, isActive: true);
            ChatLogService.Append(_settings, conversation.Title, message);
            TouchConversationLog(conversation);
            if (_settings.SpeakSentMessages == true)
            {
                Announcer.Announce(message.AccessibleText, AnnouncementPriority.Polite);
            }
        }

        private ChatMessage AddMessageTo(
            ConversationViewModel conversation,
            string senderName,
            Guid senderId,
            string text,
            ChatMessageKind kind,
            bool markUnread,
            bool isOwn,
            bool updateTitleFromSender = false,
            ChatSenderKind senderKind = ChatSenderKind.Agent,
            Guid ownerId = default,
            string? contextName = null)
        {
            var message = ChatMessage.Create(
                DateTimeOffset.Now,
                senderId,
                senderName,
                text,
                kind,
                isOwn,
                _settings,
                contextName ?? conversation.Title,
                senderKind,
                ownerId);
            var isActive = ReferenceEquals(conversation, SelectedConversation);
            conversation.AddMessage(message, markUnread && !isActive, isActive, updateTitleFromSender);
            if (isOwn == false && senderId != _selfId && SlUrlMatcher.ContainsAgentMention(text, _selfId) == true)
            {
                // flashConversationItemWidget(session, true, contains_mention): the row takes MentionFlashBgColor.
                if (isActive == false && markUnread == true)
                {
                    conversation.HasUnreadMention = true;
                }

                PlayChatMentionSound(senderKind);
            }

            CheckChatAlert(message);
            ChatLogService.Append(_settings, conversation.Title, message);
            TouchConversationLog(conversation);
            ScrollToLatest?.Invoke(this, conversation);
            return message;
        }

        public event EventHandler<ConversationViewModel>? ScrollToLatest;

        /// <summary>
        /// Leaves a group chat or conference and closes its conversation tab. Direct messages
        /// simply close their tab; Nearby chat cannot be closed.
        /// </summary>
        public async Task LeaveConversationAsync(ConversationViewModel conversation)
        {
            if (conversation.Kind == ConversationKind.Nearby)
            {
                return;
            }

            var client = _session.Client;
            try
            {
                if (client is not null)
                {
                    if (conversation.Kind == ConversationKind.Group)
                    {
                        await client.Groups
                            .LeaveChatAsync(conversation.TargetId, _sessionLifetime.Token)
                            .ConfigureAwait(true);
                    }
                    else if (conversation.Kind == ConversationKind.Conference)
                    {
                        await client.Chat
                            .LeaveConferenceAsync(conversation.TargetId, _sessionLifetime.Token)
                            .ConfigureAwait(true);
                    }
                }
            }
            catch (Exception exception)
            {
                // A conference that already ended on the server has no session left to leave;
                // close its tab instead of blocking the action.
                if (exception is not ConferenceException { Code: "ConferenceNotJoined" })
                {
                    AddSystemMessage(
                        $"Could not leave {conversation.Title}: {ErrorText.Describe(exception)}",
                        ChatMessageKind.Error);
                    return;
                }
            }

            if (conversation.Kind == ConversationKind.Group)
            {
                foreach (var pair in _groupChatSessionIds
                    .Where(pair => pair.Value == conversation.TargetId)
                    .Select(pair => pair.Key)
                    .ToArray())
                {
                    _groupChatSessionIds.Remove(pair);
                }
            }
            else if (conversation.Kind == ConversationKind.Conference)
            {
                _conferenceTitles.Remove(conversation.TargetId);
            }

            var label = conversation.Kind switch
            {
                ConversationKind.Group => "Group chat",
                ConversationKind.Conference => "Conference",
                _ => "Chat",
            };
            if (Conversations.Remove(conversation) == true)
            {
                conversation.PropertyChanged -= OnConversationPropertyChanged;
                if (ReferenceEquals(SelectedConversation, conversation))
                {
                    SelectedConversation = _nearbyConversation;
                }

                OnPropertyChanged(nameof(HasUnreadConversations));
                OnPropertyChanged(nameof(UnreadSummary));
                Announcer.Announce($"{label} closed.", AnnouncementPriority.Polite);
            }
        }

        public string DisplayNameFor(Guid agentId, string fallback)
        {
            if (agentId == _selfId && SelfName.Length > 0)
            {
                return SelfName;
            }

            if (_friendMap.TryGetValue(agentId, out var friend))
            {
                return friend.FormattedName;
            }

            if (_avatarMap.TryGetValue(agentId, out var avatar))
            {
                var formatted = avatar.FormattedName;
                if (string.IsNullOrWhiteSpace(formatted) == false && string.Equals(formatted, "Resolving name…", StringComparison.Ordinal) == false)
                {
                    return formatted;
                }
            }

            return fallback;
        }

        /// <summary>Whether a direct conversation with this resident is already open.</summary>
        private bool HasDirectConversation(Guid agentId) =>
            Conversations.Any(conversation => conversation.Kind == ConversationKind.Direct && conversation.TargetId == agentId);

        private ConversationViewModel GetOrCreateDirectConversation(Guid senderId, string senderName, bool select)
        {
            var existing = Conversations.FirstOrDefault(conversation =>
                conversation.Kind == ConversationKind.Direct && conversation.TargetId == senderId);
            if (existing is not null)
            {
                if ((existing.Title == "Unknown resident" || existing.Title == "Resolving name…")
                    && !string.IsNullOrWhiteSpace(senderName))
                {
                    existing.Title = senderName;
                }

                if (select == true)
                {
                    SelectedConversation = existing;
                }

                _ = LoadDirectHistoryAsync(existing, _sessionLifetime.Token);
                return existing;
            }

            var conversation = new ConversationViewModel(
                ConversationKind.Direct,
                senderId,
                string.IsNullOrWhiteSpace(senderName) ? "Unknown resident" : senderName);
            AddConversation(conversation, select);
            _ = LoadDirectHistoryAsync(conversation, _sessionLifetime.Token);
            return conversation;
        }

        private ConversationViewModel GetOrCreateGroupConversation(Guid groupId, bool select, string? groupName = null)
        {
            var knownName = string.IsNullOrWhiteSpace(groupName) ? null : groupName.Trim();
            var existing = Conversations.FirstOrDefault(conversation =>
                conversation.Kind == ConversationKind.Group && conversation.TargetId == groupId);
            if (existing is not null)
            {
                if (existing.Title == "Group" && knownName is not null)
                {
                    existing.Title = knownName;
                }

                if (select == true)
                {
                    SelectedConversation = existing;
                }

                return existing;
            }

            var title = knownName
                ?? _session.Client?.Names.FindCachedGroupName(groupId)?.Name
                ?? "Group";
            var conversation = new ConversationViewModel(ConversationKind.Group, groupId, title);
            AddConversation(conversation, select);
            if (title == "Group")
            {
                _ = ResolveGroupTitleAsync(conversation, groupId);
            }

            return conversation;
        }

        private ConversationViewModel GetOrCreateConferenceConversation(Guid conferenceId, string? title, bool select)
        {
            var existing = Conversations.FirstOrDefault(conversation =>
                conversation.Kind == ConversationKind.Conference && conversation.TargetId == conferenceId);
            if (existing is not null)
            {
                if (select == true)
                {
                    SelectedConversation = existing;
                }

                return existing;
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                _conferenceTitles.TryGetValue(conferenceId, out title);
            }

            var conversation = new ConversationViewModel(
                ConversationKind.Conference,
                conferenceId,
                string.IsNullOrWhiteSpace(title) ? "Conference" : title);
            AddConversation(conversation, select);
            return conversation;
        }

        /// <summary>
        /// Loads the most recent persisted IM page when a direct conversation first appears. The
        /// capability is optional; failure simply leaves the live transcript in place.
        /// </summary>
        private async Task LoadDirectHistoryAsync(ConversationViewModel conversation, CancellationToken token)
        {
            if (conversation.Kind != ConversationKind.Direct || conversation.TryBeginHistoryLoad() == false)
            {
                return;
            }

            var client = _session.Client;
            if (client is null)
            {
                conversation.MarkHistoryLoaded();
                return;
            }

            try
            {
                var page = await client.Chat
                    .GetPersistentHistoryAsync(conversation.TargetId, null, token)
                    .ConfigureAwait(true);
                var messages = page.Messages
                    // The persistent-chat page is newest first; the transcript reads oldest first.
                    .Reverse()
                    .Select(entry => CreatePersistentHistoryMessage(conversation, entry))
                    .ToArray();
                conversation.PrependHistory(messages);
            }
            catch (Exception)
            {
                conversation.MarkHistoryLoaded();
            }
        }

        /// <summary>
        /// CL1: with chat logging on, nearby chat starts with the tail of its newest local log, as the official nearby
        /// chat floater does when LogShowHistory is set (llfloaterimnearbychat.cpp:206-212,280-290). The file is
        /// read on the thread pool; rows land through <see cref="ConversationViewModel.PrependHistory"/>.
        /// </summary>
        private async Task LoadNearbyLogHistoryAsync()
        {
            var conversation = _nearbyConversation;
            if (_settings.LogChat == false || conversation.TryBeginHistoryLoad() == false)
            {
                return;
            }

            try
            {
                var title = conversation.Title;
                var lines = await Task.Run(() => ChatLogService.ReadRecentHistory(_settings, title)).ConfigureAwait(true);
                var messages = new ChatMessage[lines.Count];
                for (var index = 0; index < lines.Count; index++)
                {
                    messages[index] = ChatMessage.CreateLogged(new DateTimeOffset(lines[index].Timestamp), lines[index].Text);
                }

                conversation.PrependHistory(messages);
                DiagnosticsHub.Record("chat-history", "Nearby chat log history loaded.", new { lines = messages.Length });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                conversation.MarkHistoryLoaded();
                DiagnosticsHub.Record("chat-history", "Nearby chat log history unavailable.", new { error = exception.Message });
            }
        }

        private ChatMessage CreatePersistentHistoryMessage(ConversationViewModel conversation, PersistentChatMessage entry)
        {
            var timestamp = DateTimeOffset.TryParse(
                entry.CreatedAt,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal,
                out var parsed)
                ? parsed
                : DateTimeOffset.Now;
            var isOwn = entry.FromId == _selfId;
            var name = isOwn ? SelfName : DisplayNameFor(entry.FromId, entry.FromName);
            return ChatMessage.Create(
                timestamp,
                entry.FromId,
                name,
                entry.Text,
                ChatMessageKind.Direct,
                isOwn,
                _settings,
                conversation.Title,
                isHistory: true);
        }

        private ConversationViewModel? FindConversationForSession(Guid sessionId)
        {
            if (sessionId == Guid.Empty)
            {
                return null;
            }

            var byConference = Conversations.FirstOrDefault(conversation =>
                conversation.Kind == ConversationKind.Conference && conversation.TargetId == sessionId);
            if (byConference is not null)
            {
                return byConference;
            }

            var client = _session.Client;
            var mappedGroup = _groupChatSessionIds.TryGetValue(sessionId, out var knownGroup)
                ? knownGroup
                : Guid.Empty;
            return Conversations.FirstOrDefault(conversation =>
                conversation.Kind == ConversationKind.Group
                && (conversation.TargetId == sessionId
                    || conversation.TargetId == mappedGroup
                    || client?.Groups.GetChatSessionId(conversation.TargetId) == sessionId));
        }

        private void HandleChatHistory(ConferenceHistoryReceivedEvent history)
        {
            var conversation = FindConversationForSession(history.SessionId);
            if (conversation is null || conversation.TryBeginHistoryLoad() == false)
            {
                return;
            }

            var kind = conversation.Kind == ConversationKind.Group
                ? ChatMessageKind.Group
                : ChatMessageKind.Conference;
            var messages = history.Entries
                .TakeLast(100)
                .Select(entry =>
                {
                    var timestamp = entry.Time > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(entry.Time)
                        : DateTimeOffset.Now;
                    var isOwn = entry.FromId == _selfId;
                    var name = isOwn ? SelfName : DisplayNameFor(entry.FromId, entry.From);
                    return ChatMessage.Create(
                        timestamp,
                        entry.FromId,
                        name,
                        entry.Text,
                        kind,
                        isOwn,
                        _settings,
                        conversation.Title,
                        isHistory: true);
                })
                .ToArray();
            conversation.PrependHistory(messages);
        }

        private void HandleChatParticipantsChanged(ChatSessionParticipantsChangedEvent changed)
        {
            var conversation = FindConversationForSession(changed.SessionId);
            if (conversation is not null)
            {
                _ = RefreshChatParticipantsAsync(changed.SessionId, conversation);
            }
        }

        private async Task RefreshChatParticipantsAsync(Guid sessionId, ConversationViewModel conversation)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            var rows = client.Chat.GetSessionParticipants(sessionId);
            IReadOnlyDictionary<Guid, string> resolved = new Dictionary<Guid, string>();
            var ids = rows.Select(row => row.AgentId).Where(id => id != Guid.Empty).Distinct().ToArray();
            if (ids.Length > 0)
            {
                try
                {
                    resolved = await ResolveResidentNamesAsync(ids, _sessionLifetime.Token).ConfigureAwait(true);
                }
                catch (Exception)
                {
                    // Participant IDs remain usable when the name service is unavailable.
                }
            }

            var participants = rows
                .Select(row => new ChatParticipantViewModel(
                    row.AgentId,
                    ParticipantName(row.AgentId, resolved),
                    row.IsModerator == true,
                    row.MutedText == true))
                .OrderBy(participant => participant.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            conversation.SetParticipants(participants);
        }

        private string ParticipantName(Guid agentId, IReadOnlyDictionary<Guid, string> resolved)
        {
            if (agentId == _selfId && SelfName.Length > 0)
            {
                return SelfName;
            }

            if (resolved.TryGetValue(agentId, out var name) && string.IsNullOrWhiteSpace(name) == false)
            {
                return name;
            }

            return DisplayNameFor(agentId, agentId == Guid.Empty ? "Unknown participant" : agentId.ToString("D"));
        }

        private void AddConversation(ConversationViewModel conversation, bool select)
        {
            Conversations.Add(conversation);
            conversation.PropertyChanged += OnConversationPropertyChanged;
            if (select == true)
            {
                SelectedConversation = conversation;
            }

            OnPropertyChanged(nameof(HasUnreadConversations));
            OnPropertyChanged(nameof(UnreadSummary));
            if (_session.Client is { } client && conversation.Kind is ConversationKind.Direct or ConversationKind.Group)
            {
                _ = conversation.EnsureAvatarImageAsync(client, Textures, _sessionLifetime.Token);
            }
        }

        private async Task ResolveGroupTitleAsync(ConversationViewModel conversation, Guid groupId)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var name = await client.Names.ResolveGroupNameAsync(groupId, _sessionLifetime.Token).ConfigureAwait(true);
                if (!string.IsNullOrWhiteSpace(name.Name) && conversation.Title == "Group")
                {
                    conversation.Title = name.Name;
                }
            }
            catch (Exception)
            {
            }
        }

        private void HandleNearbyChat(NearbyChatEvent chat)
        {
            if (chat.Source == ChatSource.Agent && chat.SourceId == _selfId)
            {
                return;
            }

            if (IsRlvCommandLine(chat) == true)
            {
                return;
            }

            // What follows shows the line as the RLV restrictions let the user read it
            var shownText = RlvFilterIncomingChat(chat);
            if (shownText.Length == 0 && chat.Text.Length != 0)
            {
                // A line the user may not read, with the ellipsis setting off, is left out
                return;
            }

            // @showloc/@shownames: region, parcel and nearby residents' names inside anything but a resident's own line
            // (llfloaterimnearbychathandler.cpp: CHAT_SOURCE_AGENT is left alone)
            if (chat.Source != ChatSource.Agent)
            {
                shownText = RlvFilterText(shownText);
            }

            if (ReferenceEquals(shownText, chat.Text) == false)
            {
                chat = chat with { Text = shownText };
            }

            var isSystem = chat.Source is ChatSource.System or ChatSource.Region or ChatSource.Teleport;
            var senderKind = isSystem
                ? ChatSenderKind.System
                : chat.Source == ChatSource.Object ? ChatSenderKind.Object : ChatSenderKind.Agent;
            var ownerId = chat.Source == ChatSource.Object ? chat.OwnerId : Guid.Empty;
            if (chat.Source == ChatSource.Object
                && ownerId == Guid.Empty
                && _objectMap.TryGetValue(chat.SourceId, out var chatObject))
            {
                ownerId = chatObject.OwnerId;
            }

            if (HandleScriptDebugChat(chat, ownerId))
            {
                return;
            }

            if (isSystem == false && chat.Audibility == ChatAudibility.Fully)
            {
                NoteHeardChat(chat.SourceId);
            }
            var kind = isSystem
                ? ChatMessageKind.Server
                : chat.Kind switch
                {
                    NearbyChatKind.Whisper => ChatMessageKind.Whisper,
                    NearbyChatKind.Shout => ChatMessageKind.Shout,
                    NearbyChatKind.Debug or NearbyChatKind.Region => ChatMessageKind.Server,
                    _ => ChatMessageKind.Nearby,
                };
            var sender = isSystem
                ? string.IsNullOrWhiteSpace(chat.SenderName) ? "System" : chat.SenderName
                : string.IsNullOrWhiteSpace(chat.SenderName) ? "Unnamed object" : chat.SenderName;
            if (isSystem == false)
            {
                sender = DisplayNameFor(chat.SourceId, sender);
                if (chat.Source == ChatSource.Agent)
                {
                    sender = RlvNameFor(chat.SourceId, sender);
                }
                else
                {
                    // An object named after a nearby resident does not give the name away (llviewermessage.cpp mFromName)
                    sender = RlvFilterText(sender, filterLocation: false);
                }
            }

            var message = AddMessageTo(
                _nearbyConversation,
                sender,
                chat.SourceId,
                chat.Text,
                kind,
                markUnread: true,
                isOwn: false,
                senderKind: senderKind,
                ownerId: ownerId);

            if (isSystem == true)
            {
                AnnounceSystemMessage(message);
            }
            else
            {
                AnnounceChatMessage(_nearbyConversation, sender, chat.SourceId, chat.Text, kind, senderKind, ownerId);
            }

            // Nearby-chat bubbles sit above the speaking avatar (LLVOAvatar::addChat); object and
            // system chat stay in the chat history only.
            if (chat.Source == ChatSource.Agent)
            {
                AddChatBubble(
                    chat.SourceId,
                    chat.Text,
                    chat.Kind == NearbyChatKind.Whisper,
                    chat.Kind == NearbyChatKind.Shout);
            }
        }

        private void AnnounceChatMessage(
            ConversationViewModel conversation,
            string sender,
            Guid senderId,
            string text,
            ChatMessageKind kind,
            ChatSenderKind senderKind = ChatSenderKind.Agent,
            Guid ownerId = default)
        {
            if (_settings.AnnounceChat == false)
            {
                return;
            }

            if (_settings.AnnounceOnlyWhenUnfocused && IsWindowActive)
            {
                return;
            }

            var message = ChatMessage.Create(
                DateTimeOffset.Now,
                senderId,
                sender,
                text,
                kind,
                false,
                _settings,
                conversation.Title,
                senderKind,
                ownerId);
            Announcer.Announce(message.AccessibleText, AnnouncementPriority.Polite);
        }

        private void AnnounceSystemMessage(ChatMessage message, bool urgent = false)
        {
            if (_settings.AnnounceSystemMessages == false)
            {
                return;
            }

            if (urgent == false && _settings.AnnounceOnlyWhenUnfocused == true && IsWindowActive == true)
            {
                return;
            }

            Announcer.Announce(message.AccessibleText, urgent ? AnnouncementPriority.Assertive : AnnouncementPriority.Polite);
        }

        private void HandleInstantMessage(InstantMessageReceivedEvent message)
        {
            if (message.SenderId == _selfId || IsRlvInstantMessageQuery(message) == true)
            {
                return;
            }

            var senderName = DisplayNameFor(message.SenderId, message.SenderName);
            var isNewConversation = HasConversation(ConversationKind.Direct, message.SenderId) == false;
            var conversation = GetOrCreateDirectConversation(message.SenderId, senderName, select: false);
            PlayNewConversationSound(isNewConversation && message.IsOffline == false, message.Text);
            var sender = message.IsOffline ? $"{senderName} (offline)" : senderName;
            AddMessageTo(
                conversation,
                sender,
                message.SenderId,
                message.IsOffline ? message.Text : RlvFilterIncomingInstantMessage(message.Text, message.SenderId),
                ChatMessageKind.Direct,
                markUnread: true,
                isOwn: false);

            if (_settings.AnnounceInstantMessages == false)
            {
                return;
            }

            if (_settings.AnnounceOnlyWhenUnfocused && IsWindowActive)
            {
                return;
            }

            var chatMessage = ChatMessage.Create(
                DateTimeOffset.Now,
                message.SenderId,
                sender,
                message.Text,
                ChatMessageKind.Direct,
                false,
                _settings);
            Announcer.Announce(chatMessage.AccessibleText, AnnouncementPriority.Polite);
        }

        private void HandleGroupChat(GroupChatMessageEvent message)
        {
            if (message.SenderId == _selfId)
            {
                return;
            }

            var senderName = DisplayNameFor(message.SenderId, message.SenderName);
            var isNewConversation = HasConversation(ConversationKind.Group, message.GroupId) == false;
            var conversation = GetOrCreateGroupConversation(
                message.GroupId,
                select: false,
                groupName: _groupMap.GetValueOrDefault(message.GroupId)?.Name);
            PlayNewConversationSound(isNewConversation, message.Text);
            if (conversation.ContainsRecentMessage(message.SenderId, message.Text, TimeSpan.FromSeconds(15)))
            {
                return;
            }

            AddMessageTo(
                conversation,
                senderName,
                message.SenderId,
                message.Text,
                ChatMessageKind.Group,
                markUnread: true,
                isOwn: false);
            AnnounceChatMessage(conversation, senderName, message.SenderId, message.Text, ChatMessageKind.Group);
        }

        private void HandleConferenceMessage(ConferenceMessageReceivedEvent message)
        {
            if (message.SenderId == _selfId)
            {
                return;
            }

            var senderName = DisplayNameFor(message.SenderId, message.SenderName);
            var group = _groupMap.GetValueOrDefault(message.ConferenceId);
            if (group is null
                && _groupChatSessionIds.TryGetValue(message.ConferenceId, out var groupId) == true)
            {
                group = _groupMap.GetValueOrDefault(groupId);
            }

            if (group is not null)
            {
                var groupConversation = GetOrCreateGroupConversation(group.GroupId, select: false, groupName: group.Name);
                AddMessageTo(
                    groupConversation,
                    senderName,
                    message.SenderId,
                    message.Text,
                    ChatMessageKind.Group,
                    markUnread: true,
                    isOwn: false);
                AnnounceChatMessage(groupConversation, senderName, message.SenderId, message.Text, ChatMessageKind.Group);
                return;
            }

            var conversation = GetOrCreateConferenceConversation(message.ConferenceId, null, select: false);
            if (conversation.ContainsRecentMessage(message.SenderId, message.Text, TimeSpan.FromSeconds(15)))
            {
                return;
            }

            AddMessageTo(
                conversation,
                senderName,
                message.SenderId,
                message.Text,
                ChatMessageKind.Conference,
                markUnread: true,
                isOwn: false);
            AnnounceChatMessage(conversation, senderName, message.SenderId, message.Text, ChatMessageKind.Conference);
        }

        private void HandleInstantMessageTyping(InstantMessageTypingEvent typing)
        {
            if (typing.SenderId == _selfId)
            {
                return;
            }

            var conversation = Conversations.FirstOrDefault(candidate =>
                candidate.Kind == ConversationKind.Direct && candidate.TargetId == typing.SenderId);
            if (conversation is null)
            {
                return;
            }

            var senderName = DisplayNameFor(typing.SenderId, typing.SenderName);
            conversation.SetTyping(senderName, typing.IsTyping);
            if (typing.IsTyping && _settings.AnnounceTypingIndicators)
            {
                Announcer.Announce($"{senderName} is typing.", AnnouncementPriority.Polite);
            }
        }

        private void HandleNearbyTyping(NearbyChatTypingEvent typing)
        {
            if (typing.SourceId == _selfId)
            {
                return;
            }

            // The chat bubble shows the official "..." line while the resident is typing.
            SetChatBubbleTyping(typing.SourceId, typing.Typing);

            // Typing in nearby chat is only meaningful while the nearby tab is active.
            if (typing.Typing && _settings.AnnounceTypingIndicators && ReferenceEquals(SelectedConversation, _nearbyConversation))
            {
                var name = _session.Client?.Names.FindCachedAgentName(typing.SourceId)?.FullName ?? "Someone nearby";
                Announcer.Announce($"{name} is typing nearby.", AnnouncementPriority.Polite);
            }
        }

        private void QueueTypingSignal(string text) => QueueTypingSignal(text, SelectedConversation);

        /// <summary>
        /// Typing state for one composer. Nearby chat follows <c>LLFloaterIMNearbyChat::onChatBoxKeystroke</c>
        /// (llfloaterimnearbychat.cpp:536-549): text whose first non-blank character is '/' (a command or channel)
        /// stops typing, and <c>LLAgent::TYPING_TIMEOUT_SECS</c> (5 s, llagent.cpp:259) without a keystroke ends it.
        /// </summary>
        private void QueueTypingSignal(string text, ConversationViewModel? conversation)
        {
            if (IsConnected == false || _settings.SendTypingIndicators == false || conversation is null)
            {
                return;
            }

            if (conversation.Kind is ConversationKind.Group or ConversationKind.Conference)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            var nearby = conversation.Kind == ConversationKind.Nearby;
            if (string.IsNullOrEmpty(text) || (nearby && StopsNearbyTyping(text)))
            {
                if (ReferenceEquals(_typingConversation, conversation))
                {
                    _ = StopTypingAsync();
                }

                return;
            }

            if (_typingSent && ReferenceEquals(_typingConversation, conversation) == false)
            {
                // Typing moved to another composer: end the previous indicator before starting this one.
                _ = StopTypingAsync();
            }

            _typingStopAt = now.AddSeconds(nearby ? 5 : 6);
            if (now < _nextTypingSignal)
            {
                return;
            }

            _nextTypingSignal = now.AddSeconds(3);
            if (_typingSent == false && nearby)
            {
                NoteStartTyping();
            }

            _typingSent = true;
            _typingConversation = conversation;
            _ = SendTypingAsync(conversation, typing: true);
        }

        private static bool StopsNearbyTyping(string text)
        {
            var head = text.AsSpan().TrimStart();
            return head.IsEmpty || head[0] == '/';
        }

        private async Task SendTypingAsync(ConversationViewModel conversation, bool typing)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                if (conversation.Kind == ConversationKind.Direct)
                {
                    await client.Chat.SetTypingAsync(conversation.TargetId, typing, _sessionLifetime.Token).ConfigureAwait(true);
                }
                else if (conversation.Kind == ConversationKind.Nearby)
                {
                    await client.Chat.SendTypingAsync(typing, _sessionLifetime.Token).ConfigureAwait(true);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Typing indicators are best-effort.
            }
        }

        private async Task StopTypingAsync()
        {
            if (_typingSent == false || _typingConversation is null)
            {
                return;
            }

            var conversation = _typingConversation;
            _typingSent = false;
            _typingConversation = null;
            _nextTypingSignal = DateTimeOffset.MinValue;
            _typingStopAt = DateTimeOffset.MinValue;
            await SendTypingAsync(conversation, typing: false).ConfigureAwait(true);
        }

        private void ExpireTyping()
        {
            if (_typingSent && DateTimeOffset.UtcNow >= _typingStopAt)
            {
                _ = StopTypingAsync();
            }
        }

        private async Task<bool> TryHandleLocalCommandAsync(string text)
        {
            if (!text.StartsWith('/'))
            {
                return false;
            }

            // An emote is chat, not a command: "/me waves" and "/me's hat" go out as typed
            if (text.StartsWith("/me ", StringComparison.Ordinal) || text.StartsWith("/me'", StringComparison.Ordinal))
            {
                return false;
            }

            var space = text.IndexOf(' ');
            var command = (space < 0 ? text[1..] : text[1..space]).ToLowerInvariant();
            var argument = space < 0 ? string.Empty : text[(space + 1)..].Trim();
            var conversation = SelectedConversation ?? _nearbyConversation;

            switch (command)
            {
                case "say":
                    if (argument.Length == 0)
                    {
                        AddLocalInfo(conversation, "Usage: /say text");
                        return true;
                    }

                    await SendNearbyKindAsync(argument, NearbyChatKind.Normal).ConfigureAwait(true);
                    return true;
                case "shout":
                    if (argument.Length == 0)
                    {
                        AddLocalInfo(conversation, "Usage: /shout text");
                        return true;
                    }

                    await SendNearbyKindAsync(argument, NearbyChatKind.Shout).ConfigureAwait(true);
                    return true;
                case "whisper":
                    if (argument.Length == 0)
                    {
                        AddLocalInfo(conversation, "Usage: /whisper text");
                        return true;
                    }

                    await SendNearbyKindAsync(argument, NearbyChatKind.Whisper).ConfigureAwait(true);
                    return true;
                case "help":
                    AddLocalInfo(conversation, GetCommandHelp());
                    return true;
                case "pos":
                    AddLocalInfo(conversation, $"Region {RegionName}, position {PositionText}.");
                    return true;
                case "region":
                    AddLocalInfo(conversation, $"Region {RegionName}. Parcel {ParcelSummaryText}. Position {PositionText}.");
                    return true;
                case "balance":
                    var client = _session.Client;
                    if (client is not null)
                    {
                        _ = RefreshBalanceAsync(client, _sessionLifetime.Token);
                        AddLocalInfo(conversation, $"Current balance is {BalanceText}. Refreshing from the grid.");
                    }

                    return true;
                case "clear":
                    conversation.ClearTranscript();
                    AddLocalInfo(conversation, "Transcript cleared.");
                    return true;
                case "close":
                    CloseSelectedConversation();
                    return true;
                case "next":
                    SelectNextUnread();
                    return true;
                case "who":
                    AddLocalInfo(conversation, BuildNearbySummary());
                    return true;
                case "im":
                    await HandleImCommandAsync(argument, conversation).ConfigureAwait(true);
                    return true;
                case "reply":
                    await HandleReplyCommandAsync(argument, conversation).ConfigureAwait(true);
                    return true;
                case "tp":
                    if (argument.Length == 0)
                    {
                        AddLocalInfo(conversation, "Usage: /tp Region/X/Y/Z, or /tp home.");
                        return true;
                    }

                    if (string.Equals(argument, "home", StringComparison.OrdinalIgnoreCase))
                    {
                        await GoHomeAsync().ConfigureAwait(true);
                    }
                    else
                    {
                        await TeleportToDestinationAsync(argument).ConfigureAwait(true);
                    }

                    return true;
                case "home":
                    await GoHomeAsync().ConfigureAwait(true);
                    return true;
                case "pay":
                    await HandlePayCommandAsync(argument, conversation).ConfigureAwait(true);
                    return true;
                case "profile":
                    await HandleProfileCommandAsync(argument, conversation).ConfigureAwait(true);
                    return true;
                case "addfriend":
                    await HandleAddFriendCommandAsync(argument, conversation).ConfigureAwait(true);
                    return true;
                case "friends":
                    AddLocalInfo(conversation, BuildFriendsSummary());
                    return true;
                case "groups":
                    AddLocalInfo(conversation, BuildGroupsSummary());
                    return true;
                case "search":
                    await HandleSearchCommandAsync(argument, conversation).ConfigureAwait(true);
                    return true;
                case "sit":
                    await SitGroundAsync().ConfigureAwait(true);
                    return true;
                case "stand":
                    await StandAsync().ConfigureAwait(true);
                    return true;
                case "fly":
                    await ToggleFlyAsync().ConfigureAwait(true);
                    return true;
                case "run":
                    await ToggleRunAsync().ConfigureAwait(true);
                    return true;
                case "jump":
                    await JumpAsync().ConfigureAwait(true);
                    return true;
                case "gestures":
                    await HandleGesturesCommandAsync(conversation).ConfigureAwait(true);
                    return true;
                case "gesture":
                    await HandleGestureCommandAsync(argument, conversation).ConfigureAwait(true);
                    return true;
                default:
                    AddLocalInfo(conversation, $"Unknown command \"/{command}\". Use /help for the command list.");
                    return true;
            }
        }

        private async Task SendNearbyKindAsync(string text, NearbyChatKind kind)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                // The official runs the gesture trigger on every channel-zero chat line
                // (llfloaterimnearbychat.cpp:694-712), including /say, /shout and /whisper.
                var gestureMatch = ApplyGestureTrigger(text);
                text = gestureMatch.Text;
                if (text.Length == 0)
                {
                    InputText = string.Empty;
                    return;
                }

                // The echo shows the line as the RLV restrictions sent it: rewritten, quieter, or not at all
                var (echo, echoKind) = RlvEchoForNearbyChat(text, kind);
                await client.Chat.SendNearbyAsync(text, kind, _sessionLifetime.Token).ConfigureAwait(true);
                var messageKind = echoKind switch
                {
                    NearbyChatKind.Shout => ChatMessageKind.Shout,
                    NearbyChatKind.Whisper => ChatMessageKind.Whisper,
                    _ => ChatMessageKind.Nearby,
                };
                if (echo is { Length: > 0 })
                {
                    AddOwnMessage(_nearbyConversation, echo, messageKind);
                }

                InputText = string.Empty;
            }
            catch (Exception exception)
            {
                var message = ErrorText.Describe(exception);
                AddLocalInfo(SelectedConversation ?? _nearbyConversation, message, ChatMessageKind.Error);
                Announcer.Announce(message, AnnouncementPriority.Assertive);
            }
        }

        private void AddLocalInfo(ConversationViewModel conversation, string text, ChatMessageKind kind = ChatMessageKind.System)
        {
            AddMessageTo(conversation, "System", Guid.Empty, text, kind, markUnread: false, isOwn: false);
        }

        private string GetCommandHelp()
        {
            return "Chat: /say text, /shout text, /whisper text. People: /im First Last [message], /reply text, /profile [name], /addfriend First Last, /friends, /groups, /search query. Movement: /tp Region/X/Y/Z, /tp home, /home, /sit, /stand, /fly, /run, /jump. Gestures: /gestures, /gesture name|trigger|number. Status: /pos, /region, /who, /balance, /clear, /next, /close, /help. Messages without a slash go to the selected conversation; a word matching an active gesture's trigger plays it.";
        }

        /// <summary>Lists the active gestures with their trigger, key and step count (agent/debug helper).</summary>
        private async Task HandleGesturesCommandAsync(ConversationViewModel conversation)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Gestures.EnsureLoadedAsync(_sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception error)
            {
                AddLocalInfo(conversation, $"Could not load gestures: {ErrorText.Describe(error)}.", ChatMessageKind.Error);
                return;
            }

            var active = client.Gestures.Active;
            if (active.Count == 0)
            {
                AddLocalInfo(conversation, "No active gestures (the login gesture list and Current Outfit Folder gesture links are both empty).");
                return;
            }

            var lines = active.Select((gesture, index) =>
            {
                var trigger = gesture.Trigger.Length > 0 ? $"trigger \"{gesture.Trigger}\"" : "no trigger";
                var playing = client.Gestures.IsPlaying(gesture.ItemId) ? ", playing" : string.Empty;
                return $"{index + 1}. {gesture.Name} — {trigger}, {DescribeGestureKey(gesture.Key, gesture.Mask)}, {gesture.Steps.Count} steps{playing}";
            }).ToArray();
            AddLocalInfo(conversation, string.Join('\n', lines));
        }

        /// <summary>Plays one active gesture by name, trigger, 1-based list index or item UUID.</summary>
        private async Task HandleGestureCommandAsync(string argument, ConversationViewModel conversation)
        {
            if (argument.Length == 0)
            {
                AddLocalInfo(conversation, "Usage: /gesture <name|trigger|number|item-id>.");
                return;
            }

            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Gestures.EnsureLoadedAsync(_sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception error)
            {
                AddLocalInfo(conversation, $"Could not load gestures: {ErrorText.Describe(error)}.", ChatMessageKind.Error);
                return;
            }

            if (ResolveActiveGesture(client, argument) is not { } gesture)
            {
                AddLocalInfo(conversation, $"No active gesture matches \"{argument}\". Use /gestures to list them.");
                return;
            }

            StartGesture(gesture);
            AddLocalInfo(conversation, $"Playing gesture \"{gesture.Name}\".");
        }

        private string BuildNearbySummary()
        {
            if (RlvHidesNearby)
            {
                return "Unable to see the presence of nearby avatars due to RLV restrictions.";
            }

            if (NearbyAvatars.Count == 0)
            {
                return "No other avatars tracked nearby yet.";
            }

            var names = NearbyAvatars
                .OrderBy(avatar => avatar.Distance ?? double.MaxValue)
                .Take(20)
                .Select(avatar => $"{avatar.DisplayName} ({avatar.DistanceText})");
            return $"{NearbyAvatars.Count} other avatars nearby: {string.Join("; ", names)}.";
        }

        private string BuildFriendsSummary()
        {
            if (Friends.Count == 0)
            {
                return "No friends are loaded yet.";
            }

            var list = Friends.Take(40).Select(friend => $"{friend.Name} ({(friend.Online ? "online" : "offline")})");
            return $"{Friends.Count} friends. {string.Join("; ", list)}{(Friends.Count > 40 ? "; and more." : ".")}";
        }

        private string BuildGroupsSummary()
        {
            if (Groups.Count == 0)
            {
                return "No groups are loaded yet.";
            }

            var list = Groups.Take(40).Select(group => group.IsActive ? $"{group.Name} (active)" : group.Name);
            return $"{Groups.Count} groups: {string.Join("; ", list)}{(Groups.Count > 40 ? "; and more." : ".")}";
        }

        private async Task HandleImCommandAsync(string argument, ConversationViewModel fallback)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            var tokens = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                AddLocalInfo(fallback, "Usage: /im First Last [message]");
                return;
            }

            string nameQuery;
            string message;
            if (tokens.Length == 1)
            {
                nameQuery = tokens[0];
                message = string.Empty;
            }
            else
            {
                nameQuery = $"{tokens[0]} {tokens[1]}";
                message = tokens.Length > 2 ? string.Join(' ', tokens[2..]) : string.Empty;
            }

            var resolved = await ResolveResidentAsync(nameQuery).ConfigureAwait(true);
            if (resolved is not { } target)
            {
                AddLocalInfo(fallback, $"No resident named {nameQuery} was found.");
                return;
            }

            if (RlvPermitsStartingConversation(target.Id, HasDirectConversation(target.Id)) == false)
            {
                return;
            }

            var conversation = GetOrCreateDirectConversation(target.Id, target.Name, select: true);
            if (message.Length == 0)
            {
                FocusComposerRequested?.Invoke(this, EventArgs.Empty);
                AddLocalInfo(conversation, $"Instant message conversation with {target.Name} opened.");
                return;
            }

            try
            {
                await client.Chat.SendDirectAsync(target.Id, message, _sessionLifetime.Token).ConfigureAwait(true);
                AddOwnMessage(conversation, message, ChatMessageKind.Direct);
            }
            catch (Exception exception)
            {
                AddLocalInfo(conversation, ErrorText.Describe(exception), ChatMessageKind.Error);
            }
        }

        private async Task HandleReplyCommandAsync(string argument, ConversationViewModel fallback)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            if (argument.Length == 0)
            {
                AddLocalInfo(fallback, "Usage: /reply message");
                return;
            }

            var conversation = Conversations.LastOrDefault(candidate => candidate.Kind == ConversationKind.Direct);
            if (conversation is null)
            {
                AddLocalInfo(fallback, "There is no recent instant message conversation to reply to.");
                return;
            }

            try
            {
                await client.Chat.SendDirectAsync(conversation.TargetId, argument, _sessionLifetime.Token).ConfigureAwait(true);
                AddOwnMessage(conversation, argument, ChatMessageKind.Direct);
            }
            catch (Exception exception)
            {
                AddLocalInfo(conversation, ErrorText.Describe(exception), ChatMessageKind.Error);
            }
        }

        private async Task HandlePayCommandAsync(string argument, ConversationViewModel conversation)
        {
            var tokens = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                AddLocalInfo(conversation, "Usage: /pay First Last amount, or /pay amount First Last.");
                return;
            }

            int amount;
            string nameQuery;
            if (int.TryParse(tokens[0], out amount) && amount > 0)
            {
                nameQuery = string.Join(' ', tokens[1..]);
            }
            else if (int.TryParse(tokens[^1], out amount) && amount > 0)
            {
                nameQuery = string.Join(' ', tokens[..^1]);
            }
            else
            {
                AddLocalInfo(conversation, "Usage: /pay First Last amount, or /pay amount First Last.");
                return;
            }

            var objectMatch = NearbyObjects.FirstOrDefault(candidate =>
                string.Equals(candidate.DisplayName, nameQuery, StringComparison.CurrentCultureIgnoreCase));
            if (objectMatch is not null)
            {
                RequestPayAsync(objectMatch.ObjectId, objectMatch.DisplayName, isObject: true);
                return;
            }

            var resolved = await ResolveResidentAsync(nameQuery).ConfigureAwait(true);
            if (resolved is not { } target)
            {
                AddLocalInfo(conversation, $"No resident or nearby object named {nameQuery} was found.");
                return;
            }

            if (RlvPermits(RlvViewerFeature.PayResident) == false)
            {
                return;
            }

            PayRequested?.Invoke(this, new PayRequest(target.Id, target.Name, IsObject: false, SuggestedAmount: amount));
        }

        private async Task HandleProfileCommandAsync(string argument, ConversationViewModel conversation)
        {
            if (argument.Length == 0)
            {
                RequestResidentProfile(SelfId, SelfLegacyName);
                return;
            }

            var resolved = await ResolveResidentAsync(argument).ConfigureAwait(true);
            if (resolved is not { } target)
            {
                AddLocalInfo(conversation, $"No resident named {argument} was found.");
                return;
            }

            RequestResidentProfile(target.Id, target.Name);
        }

        private async Task HandleAddFriendCommandAsync(string argument, ConversationViewModel conversation)
        {
            if (argument.Length == 0)
            {
                AddLocalInfo(conversation, "Usage: /addfriend First Last");
                return;
            }

            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            var resolved = await ResolveResidentAsync(argument).ConfigureAwait(true);
            if (resolved is not { } target)
            {
                AddLocalInfo(conversation, $"No resident named {argument} was found.");
                return;
            }

            try
            {
                await client.Friends.OfferAsync(target.Id, "Would you like to be friends?", _sessionLifetime.Token).ConfigureAwait(true);
                AddLocalInfo(conversation, $"Friendship offer sent to {target.Name}.");
                Announcer.Announce($"Friendship offer sent to {target.Name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                AddLocalInfo(conversation, ErrorText.Describe(exception), ChatMessageKind.Error);
            }
        }

        private async Task HandleSearchCommandAsync(string argument, ConversationViewModel conversation)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            if (argument.Length == 0)
            {
                AddLocalInfo(conversation, "Usage: /search name");
                return;
            }

            try
            {
                var people = await client.Directory.FindPeopleAsync(argument, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                if (people.Count == 0)
                {
                    AddLocalInfo(conversation, $"No residents matched {argument}.");
                    return;
                }

                var matches = people.Take(10).Select(person =>
                    $"{person.DisplayName}{(person.Online ? " (online)" : string.Empty)}");
                AddLocalInfo(conversation, $"Search results: {string.Join("; ", matches)}. Use /im or /profile with a full name.");
            }
            catch (Exception exception)
            {
                AddLocalInfo(conversation, ErrorText.Describe(exception), ChatMessageKind.Error);
            }
        }

        public async Task<bool> MuteResidentByNameAsync(string query)
        {
            var client = _session.Client;
            if (client is null || string.IsNullOrWhiteSpace(query))
            {
                return false;
            }

            var resolved = await ResolveResidentAsync(query).ConfigureAwait(true);
            if (resolved is not { } target)
            {
                AddSystemMessage($"No resident named {query} was found.", ChatMessageKind.Notice);
                Announcer.Announce($"No resident named {query} was found.", AnnouncementPriority.Assertive);
                return false;
            }

            try
            {
                await client.Chat.AddServerMuteAsync(target.Id, target.Name, ObjectMuteType.Agent, 0, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Muted {target.Name}.", ChatMessageKind.Notice);
                Announcer.Announce($"Muted {target.Name}.", AnnouncementPriority.Polite);
                return true;
            }
            catch (Exception exception)
            {
                ReportError(exception);
                return false;
            }
        }

        public async Task OfferInventoryItemToAsync(Guid itemId, string residentName)
        {
            var client = _session.Client;
            if (client is null || itemId == Guid.Empty)
            {
                return;
            }

            var resolved = await ResolveResidentAsync(residentName).ConfigureAwait(true);
            if (resolved is not { } target)
            {
                AddSystemMessage($"No resident named {residentName} was found.", ChatMessageKind.Notice);
                Announcer.Announce($"No resident named {residentName} was found.", AnnouncementPriority.Assertive);
                return;
            }

            try
            {
                await client.Inventory.OfferItemAsync(target.Id, itemId, _sessionLifetime.Token).ConfigureAwait(true);
                // VEFFECT giveInventory (llgiveinventory.cpp:411-416): a 1 s beam from us to the recipient's avatar,
                // when the recipient is in view (findObject(to_agent)).
                if (RenderScene.TryGetObject(target.Id, out var recipient) && recipient is not null)
                {
                    BroadcastSpiralEffect(SimMessages.ViewerEffectBeam, _selfId, target.Id, null, 1f, "give-inventory");
                }

                AddSystemMessage($"Inventory offer sent to {target.Name}.", ChatMessageKind.Notice);
                Announcer.Announce($"Inventory offer sent to {target.Name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task OfferFriendshipAsync(Guid agentId, string name, string? reason = null)
        {
            var client = _session.Client;
            if (client is null || agentId == Guid.Empty || agentId == _selfId)
            {
                return;
            }

            try
            {
                var text = string.IsNullOrWhiteSpace(reason) ? "Would you like to be friends?" : reason.Trim();
                await client.Friends.OfferAsync(agentId, text, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Friendship offer sent to {name}.", ChatMessageKind.Notice);
                Announcer.Announce($"Friendship offer sent to {name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task RequestTeleportFromAsync(Guid agentId, string name, string? reason = null)
        {
            var client = _session.Client;
            if (client is null || agentId == Guid.Empty || agentId == _selfId)
            {
                return;
            }

            try
            {
                var text = string.IsNullOrWhiteSpace(reason) ? "Could you please offer me a teleport?" : reason.Trim();
                await client.Teleport.RequestFromAsync(
                    agentId,
                    text,
                    _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Teleport request sent to {name}.", ChatMessageKind.Notice);
                Announcer.Announce($"Teleport request sent to {name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task BlockResidentAsync(Guid agentId, string name, bool confirm = true)
        {
            var client = _session.Client;
            if (client is null || agentId == Guid.Empty || agentId == _selfId)
            {
                return;
            }

            if (confirm == true
                && ConfirmAsync is not null
                && !await ConfirmAsync("Block resident", $"Block {name}? You will no longer see their chat or instant messages.").ConfigureAwait(true))
            {
                return;
            }

            try
            {
                await client.Chat.AddServerMuteAsync(agentId, name, ObjectMuteType.Agent, 0, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Blocked {name}.", ChatMessageKind.Notice);
                Announcer.Announce($"Blocked {name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task OfferFriendshipByNameAsync(string query, string? reason = null)
        {
            var client = _session.Client;
            if (client is null || string.IsNullOrWhiteSpace(query))
            {
                return;
            }

            var resolved = await ResolveResidentAsync(query).ConfigureAwait(true);
            if (resolved is not { } target)
            {
                AddSystemMessage($"No resident named {query} was found.", ChatMessageKind.Notice);
                Announcer.Announce($"No resident named {query} was found.", AnnouncementPriority.Assertive);
                return;
            }

            try
            {
                var text = string.IsNullOrWhiteSpace(reason) ? "Would you like to be friends?" : reason.Trim();
                await client.Friends.OfferAsync(target.Id, text, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Friendship offer sent to {target.Name}.", ChatMessageKind.Notice);
                Announcer.Announce($"Friendship offer sent to {target.Name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        internal async Task<(Guid Id, string Name)?> ResolveResidentAsync(string query)
        {
            var client = _session.Client;
            if (client is null || string.IsNullOrWhiteSpace(query))
            {
                return null;
            }

            var needle = query.Trim();
            var localFriend = Friends.FirstOrDefault(friend =>
                string.Equals(friend.Name, needle, StringComparison.CurrentCultureIgnoreCase));
            if (localFriend is not null)
            {
                return (localFriend.AgentId, localFriend.Name);
            }

            var nearby = NearbyAvatars.FirstOrDefault(avatar =>
                string.Equals(avatar.Name, needle, StringComparison.CurrentCultureIgnoreCase));
            if (nearby is not null)
            {
                return (nearby.AgentId, nearby.Name);
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var search = await client.Names.SearchAsync(needle, timeout.Token).ConfigureAwait(true);
                if (search.Matches.Count > 0)
                {
                    var match = search.Matches.FirstOrDefault(candidate =>
                                    string.Equals(candidate.DisplayName, needle, StringComparison.CurrentCultureIgnoreCase)
                                    || string.Equals(candidate.Username.Replace('.', ' '), needle, StringComparison.CurrentCultureIgnoreCase))
                                ?? search.Matches[0];
                    var name = string.IsNullOrWhiteSpace(match.DisplayName) || match.DisplayName == "??"
                        ? match.Username.Replace('.', ' ')
                        : match.DisplayName;
                    return (match.AgentId, name);
                }
            }
            catch (Exception)
            {
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var people = await client.Directory.FindPeopleAsync(needle, cancellationToken: timeout.Token).ConfigureAwait(true);
                var match = people.FirstOrDefault(candidate =>
                                string.Equals(candidate.DisplayName, needle, StringComparison.CurrentCultureIgnoreCase))
                            ?? people.FirstOrDefault();
                if (match is not null)
                {
                    return (match.AgentId, match.DisplayName);
                }
            }
            catch (Exception)
            {
            }

            return null;
        }
    }
}
