using System.Globalization;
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
            var now = TrueTime.UtcNow;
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
                var now = TrueTime.UtcNow;
                if (_chatBubbles.TryGetValue(avatarId, out var state) == false)
                {
                    state = new ChatBubbleState { UpdatedAt = now };
                    _chatBubbles[avatarId] = state;
                }

                state.TypingUntil = now.AddSeconds(WorldAvatarChatBubbleText.TypingSeconds);
                RefreshChatBubbleDirectory();
                RefreshTypingTags();
                return;
            }

            if (_chatBubbles.TryGetValue(avatarId, out var existing) && existing.TypingUntil != default)
            {
                existing.TypingUntil = default;
                RefreshChatBubbleDirectory();
                RefreshTypingTags();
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
            var now = TrueTime.UtcNow;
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
                RefreshTypingTags();
            }
        }

        /// <summary>Whether the name tag says "Typing"; the chat bubble shows it when bubbles are on.</summary>
        private bool IsTypingNearby(Guid avatarId) => _settings.WorldUseChatBubbles == false
            && _chatBubbles.TryGetValue(avatarId, out var state) && state.TypingUntil > TrueTime.UtcNow;

        private void RefreshTypingTags()
        {
            if (_settings.WorldUseChatBubbles == false)
            {
                RefreshNameTagDirectory();
            }
        }

        private void RefreshChatBubbleDirectory()
        {
            var now = TrueTime.UtcNow;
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
                    QueueTypingSignal(value, WorldChatConversation);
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
                if (SetProperty(ref _worldChatOpen, value) && value == false)
                {
                    if (ReferenceEquals(_typingConversation, WorldChatConversation))
                    {
                        _ = StopTypingAsync();
                    }

                    SetWorldChatTarget(null);
                }
            }
        }

        /// <summary>
        /// Sends the World bar's text as nearby chat through the same channel/gesture/command path as
        /// the main composer, without disturbing the selected conversation or its draft.
        /// </summary>
        /// <summary>Ctrl+Up and Ctrl+Down: puts an earlier or later sent line into the chat box, or the world view's. False at the end.</summary>
        public bool RecallSentLine(bool older, bool inWorldBar)
        {
            var lines = (inWorldBar ? WorldChatConversation : SelectedConversation ?? _nearbyConversation).SentLines;
            if ((older ? lines.Older(inWorldBar ? WorldChatText : InputText) : lines.Newer()) is not { } line)
            {
                return false;
            }

            if (inWorldBar)
            {
                WorldChatText = line;
            }
            else
            {
                SetInputWithoutTyping(line);
            }

            return true;
        }

        public async Task SendWorldChatAsync()
        {
            var text = WorldChatText.Trim();
            if (text.Length == 0 || IsConnected == false)
            {
                return;
            }

            var conversation = WorldChatConversation;
            if (conversation.Kind == ConversationKind.Direct && Conversations.Contains(conversation) == false)
            {
                // Closed while the answer was written
                conversation = GetOrCreateDirectConversation(conversation.TargetId, conversation.Title, select: false);
            }

            WorldChatText = string.Empty;
            UntranslatedWorldChat = string.Empty;
            // A send consumes the line, so the bar folds away again and the viewport gets the height
            // back; the shell moves focus out of the now-hidden text box.
            WorldChatOpen = false;
            if (await SendLineAsync(conversation, text).ConfigureAwait(true) == false)
            {
                KeepUnsent(conversation, text);
            }
            else if (conversation.Kind == ConversationKind.Direct)
            {
                conversation.MarkRead();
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
                    isSilenced = conversation.IsSilenced,
                    isPinned = conversation.IsPinned,
                    participants = conversation.Participants.Take(50).Select(static participant => new { participant.AgentId, participant.DisplayName, participant.IsModerator, participant.IsTextMuted }).ToArray(),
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
                            suffix = message.SenderSuffix,
                        })
                        .ToArray(),
                }).ToArray(),
                closed = _closedChats.Select(static chat => chat.Conversation.Title).ToArray(),
                overWorld = WorldChatLines.Select(static line => new { line.Sender, line.Text, line.Opacity }).ToArray(),
            };
        }

        private async Task SendCurrentAsync()
        {
            var conversation = SelectedConversation ?? _nearbyConversation;
            var line = InputText;
            if (await SendLineAsync(conversation, line).ConfigureAwait(true) == false)
            {
                return;
            }

            // Meanwhile more may have been typed, or another chat with its own text may be selected ("/im name" does that)
            conversation.UntranslatedDraft = string.Empty;
            if (ReferenceEquals(conversation, SelectedConversation ?? _nearbyConversation))
            {
                conversation.Draft = string.Empty;
                InputText = WithoutSent(InputText, line);
            }
            else
            {
                conversation.Draft = WithoutSent(conversation.Draft, line);
            }
        }

        /// <summary>What is left in the text box after a line was sent: only what was typed since.</summary>
        internal static string WithoutSent(string box, string sent) =>
            box.StartsWith(sent, StringComparison.Ordinal) ? box[sent.Length..].TrimStart() : box;

        /// <summary>
        /// Sends a line to a conversation, or runs it as a command or gesture. False when it was not sent and belongs back in
        /// its box; a failure is told in the conversation.
        /// </summary>
        public async Task<bool> SendLineAsync(ConversationViewModel conversation, string line)
        {
            var text = line.Trim();
            if (text.Length == 0 || IsConnected == false)
            {
                return false;
            }

            conversation.SentLines.Add(text);
            var channel = 0;
            // The official strips a leading special channel number before any trigger
            // (LLFloaterIMNearbyChat::sendChat, llfloaterimnearbychat.cpp:687), and only channel-zero
            // text runs the gesture trigger and chat-type triggers.
            var gestureTriggered = false;
            if (conversation.Kind == ConversationKind.Nearby)
            {
                text = _session.Client?.Chat.StripChannel(text, out channel) ?? text;
                if (text.Length == 0)
                {
                    return true;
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
                            return true;
                        }
                    }
                }
                else
                {
                    DiagnosticsHub.Record("chat", "Nearby chat sent on a special channel.", new { channel, text });
                }
            }

            if (gestureTriggered == false && channel == 0 && RollDice(text) is { } rolled)
            {
                // What fell is said, where the others in the conversation see it
                text = rolled;
                gestureTriggered = true;
            }

            if (gestureTriggered == false && channel == 0 && await TryHandleLocalCommandAsync(text, conversation).ConfigureAwait(true))
            {
                return true;
            }

            // Emoji text activation triggers (e.g. ":)" -> 😊, ":smile:" -> 😄). Applied after the
            // channel and gesture/command parsing so "/123 :)" speaks the emoji on channel 123.
            text = EmojiShortcodes.Replace(text);
            if (_settings.CloseBrackets && channel == 0)
            {
                text = ChatBrackets.Close(text);
            }

            // A script on a channel gets the name as typed
            text = channel == 0 ? Mentions.ToLinks(text, conversation.PickedMentions) : text;

            var client = _session.Client;
            if (client is null)
            {
                return false;
            }

            return await SendPartsAsync(client, conversation, channel == 0 ? ChatParts.Split(text) : [text], channel).ConfigureAwait(true);
        }

        private async Task<bool> SendPartsAsync(SecondLifeClient client, ConversationViewModel conversation, IReadOnlyList<string> parts, int channel)
        {
            var token = _sessionLifetime.Token;
            await StopTypingAsync().ConfigureAwait(true);
            if (parts.Count > ChatParts.MaximumParts)
            {
                StatusDetail = $"That is too long for a chat: at most {ChatParts.MaximumParts * ChatParts.MaximumBytes:N0} bytes. A notecard holds more.";
                Announcer.Announce(StatusDetail, AnnouncementPriority.Assertive);
                return false;
            }

            for (var index = 0; index < parts.Count; index++)
            {
                if (await SendPartAsync(client, conversation, parts[index], channel, token).ConfigureAwait(true))
                {
                    continue;
                }

                if (index > 0)
                {
                    AddMessageTo(conversation, "System", Guid.Empty, $"Only the first {index} of {parts.Count} parts were sent.", ChatMessageKind.Error, markUnread: false, isOwn: false);
                }

                // The line stays in the box only when nothing of it went out; Ctrl+Up has it otherwise
                return index > 0;
            }

            return true;
        }

        private async Task<bool> SendPartAsync(SecondLifeClient client, ConversationViewModel conversation, string text, int channel, CancellationToken token, NearbyChatKind nearbyKind = NearbyChatKind.Normal)
        {
            try
            {
                var kind = ChatMessageKind.Nearby;
                switch (conversation.Kind)
                {
                    case ConversationKind.Nearby:
                        await client.Chat.SendNearbyAsync(text, nearbyKind, channel, token).ConfigureAwait(true);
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
                var echo = conversation.Kind == ConversationKind.Nearby ? RlvEchoForNearbyChat(text, nearbyKind, channel) : text;
                if (nearbyKind != NearbyChatKind.Normal && conversation.Kind == ConversationKind.Nearby)
                {
                    kind = RlvEchoForNearbyChat(text, nearbyKind).Kind switch
                    {
                        NearbyChatKind.Shout => ChatMessageKind.Shout,
                        NearbyChatKind.Whisper => ChatMessageKind.Whisper,
                        _ => ChatMessageKind.Nearby,
                    };
                }

                if (echo is { Length: > 0 })
                {
                    AddOwnMessage(conversation, echo, kind);
                    RecordUsedEmojis(echo);
                }

                return true;
            }
            catch (Exception exception)
            {
                var message = ErrorText.Describe(exception);
                AddMessageTo(conversation, "System", Guid.Empty, message, ChatMessageKind.Error, markUnread: false, isOwn: false);
                StatusDetail = message;
                Announcer.Announce(message, AnnouncementPriority.Assertive);
                return false;
            }
        }

        private void AddOwnMessage(ConversationViewModel conversation, string text, ChatMessageKind kind)
        {
            var message = ChatMessage.Create(
                TrueTime.Now,
                _selfId,
                SelfName,
                text,
                kind,
                isOwn: true,
                _settings,
                conversation.Title,
                isModerator: conversation.IsModerator(_selfId));
            conversation.AddMessage(message, markUnread: false, isActive: true);
            ShowOverWorld(conversation, message);
            NoteRecentRecipient(conversation);
            SaveChatLine(conversation, message);
            TouchConversationLog(conversation);
            if (_settings.SpeakSentMessages == true)
            {
                AnnounceMessage(message);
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
                TrueTime.Now,
                senderId,
                senderName,
                text,
                kind,
                isOwn,
                _settings,
                contextName ?? conversation.Title,
                senderKind,
                ownerId,
                isModerator: senderKind == ChatSenderKind.Agent && conversation.IsModerator(senderId));
            var isActive = ReferenceEquals(conversation, SelectedConversation) || conversation.IsReadInOwnWindow;
            var isQuiet = isOwn == false && conversation.Kind == ConversationKind.Group && IsGroupQuiet(conversation.TargetId);
            var isHidden = isOwn == false && conversation.HidesLine(message);
            markUnread = markUnread && isQuiet == false && isHidden == false;
            if (isOwn == false && senderKind == ChatSenderKind.Agent)
            {
                NoteRecentSpeaker(conversation, senderId, senderName, kind);
                if (kind == ChatMessageKind.Direct)
                {
                    _lastMessageFrom = conversation.TargetId;
                }
            }

            var isSeen = conversation.IsReadInOwnWindow || (isActive && IsWindowActive);
            conversation.AddMessage(
                message,
                markUnread && !isActive,
                isActive,
                updateTitleFromSender,
                isMissed: markUnread && isOwn == false && isSeen == false,
                // A translation that is on its way looks for the line it was asked for
                joinRepeats: _settings.JoinRepeatedChat && (_settings.TranslateChat && _settings.TranslateObjectChat) == false,
                selfId: _selfId);
            if (isHidden == false)
            {
                ShowOverWorld(conversation, message);
            }

            var wantsPopup = false;
            if (isQuiet || isHidden)
            {
                // Shown, and nothing more
            }
            else if (isOwn == false && senderId != _selfId && SlUrlMatcher.ContainsAgentMention(text, _selfId) == true)
            {
                // flashConversationItemWidget(session, true, contains_mention): the row takes MentionFlashBgColor.
                if (isActive == false && markUnread == true)
                {
                    conversation.HasUnreadMention = true;
                }
                else if (isSeen == false && markUnread == true)
                {
                    conversation.HasMissedMention = true;
                }

                PlayChatMentionSound(senderKind);
                RequestAttention("mention");
                wantsPopup = markUnread;
            }
            else if (isOwn == false && markUnread == true && conversation.IsReadInOwnWindow == false
                && conversation.Kind == ConversationKind.Direct && kind != ChatMessageKind.System)
            {
                RequestAttention("instant message");
                wantsPopup = true;
            }

            if (isQuiet == false)
            {
                // An alert text is found in hidden lines too
                wantsPopup |= CheckChatAlert(message);
                if (isOwn == false && markUnread && senderId != _selfId && kind != ChatMessageKind.System)
                {
                    if (conversation.Kind != ConversationKind.Nearby || senderKind == ChatSenderKind.Agent)
                    {
                        NoteWhileAway(conversation, SlUrlMatcher.ContainsAgentMention(text, _selfId));
                    }

                    // A mention that makes its own sound does not make this one too (play_snd_mention)
                    var mentions = _settings.PlaySoundChatMention && senderKind != ChatSenderKind.Object && SlUrlMatcher.ContainsAgentMention(text, _selfId);
                    PlayMessageSound(mentions ? MessageSounds.None : MessageSoundRules.For(conversation.Kind, senderKind, IsFriend(senderId)));
                }
            }

            if (wantsPopup)
            {
                RequestMessagePopup(conversation, message);
            }

            SaveChatLine(conversation, message);
            TouchConversationLog(conversation);
            TranslateByItself(conversation, message);
            return message;
        }

        /// <summary>
        /// Something a user would want to know about while another program is in front: an instant message, a mention or an
        /// alert text. The argument names it. Quiet while Do Not Disturb is on.
        /// </summary>
        public event EventHandler<string>? AttentionRequested;

        private void RequestAttention(string reason)
        {
            if (_settings.FlashTaskbar == true && IsDoNotDisturbOn() == false)
            {
                AttentionRequested?.Invoke(this, reason);
            }
        }

        /// <summary>A message for a small window of its own: what <see cref="AttentionRequested"/> is about.</summary>
        public event EventHandler<MessagePopupRequest>? MessagePopupRequested;

        private void RequestMessagePopup(ConversationViewModel conversation, ChatMessage message)
        {
            if (_settings.ShowMessagePopups == true && conversation.IsReadInOwnWindow == false && IsDoNotDisturbOn() == false)
            {
                MessagePopupRequested?.Invoke(this, new MessagePopupRequest(conversation, message));
            }
        }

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
                NoteChatClosed(conversation);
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

        /// <summary>A resident's name as the world shows it: a stand-in under <c>@shownames</c>.</summary>
        public string DisplayNameFor(Guid agentId, string fallback)
        {
            return RlvHidesName(agentId) ? RlvNameFor(agentId, fallback) : ResidentNameFor(agentId, fallback);
        }

        /// <summary>A resident's name whatever restrictions hold, for conversations and the friends list.</summary>
        public string ResidentNameFor(Guid agentId, string fallback)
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

            return RememberedNameOf(agentId) is { } remembered
                ? LabelledName(agentId, remembered, _session.Client?.Names.FindLastDisplayName(agentId)?.Username, fallback)
                : LabelledName(agentId, fallback, null, fallback);
        }

        /// <summary>Whether a direct conversation with this resident is already open.</summary>
        private bool HasDirectConversation(Guid agentId) =>
            Conversations.Any(conversation => conversation.Kind == ConversationKind.Direct && conversation.TargetId == agentId);

        private ConversationViewModel GetOrCreateDirectConversation(Guid senderId, string senderName, bool select)
        {
            senderName = NameWithoutLabel(senderId, senderName);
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
                string.IsNullOrWhiteSpace(senderName) ? "Unknown resident" : senderName)
            {
                Label = LabelFor(senderId)?.Name ?? string.Empty,
            };
            _ = LogNameOf(conversation) == conversation.Title ? ResolveLogNameAsync(senderId) : Task.CompletedTask;
            AddConversation(conversation, select);
            ReleaseHeldMessages(conversation);
            _ = LoadDirectHistoryAsync(conversation, _sessionLifetime.Token);
            NameChatsSoon();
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
                conversation.NoteOlder(page.NextCursor, page.MayHaveOlder);
                conversation.PrependHistory(messages);
            }
            catch (Exception)
            {
                conversation.MarkHistoryLoaded();
            }
        }

        /// <summary>
        /// CL1: with chat logging on, nearby chat starts with the tail of its local logs, as the official nearby
        /// chat floater does when LogShowHistory is set (llfloaterimnearbychat.cpp:206-212,280-290). The file is
        /// read on the thread pool; rows land through <see cref="ConversationViewModel.PrependHistory"/>.
        /// </summary>
        private async Task LoadNearbyLogHistoryAsync()
        {
            await DeleteOldChatsAsync().ConfigureAwait(true);
            var conversation = _nearbyConversation;
            if (_settings.LogChat == false || conversation.TryBeginHistoryLoad() == false)
            {
                return;
            }

            try
            {
                var title = conversation.Title;
                var lines = await Task.Run(() => ChatLogService.ReadTranscript(_settings.ResolvedChatLogDirectory, saved => ChatLogService.IsSameTitle(saved, title))).ConfigureAwait(true);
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
                : TrueTime.Now;
            var isOwn = entry.FromId == _selfId;
            var name = isOwn ? SelfName : ResidentNameFor(entry.FromId, entry.FromName);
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
                .Where(entry => entry.FromId == _selfId || IsHiddenChat(entry.Text, entry.From, fromObject: false) == false)
                .Select(entry =>
                {
                    var timestamp = entry.Time > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(entry.Time)
                        : TrueTime.Now;
                    var isOwn = entry.FromId == _selfId;
                    var name = isOwn ? SelfName : ResidentNameFor(entry.FromId, entry.From);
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

            // The names took time: with the rows from before, a mute that came meanwhile would be undone
            rows = client.Chat.GetSessionParticipants(sessionId);
            var participants = rows
                .Select(row => new ChatParticipantViewModel(
                    row.AgentId,
                    ParticipantName(row.AgentId, resolved),
                    row.IsModerator == true,
                    row.MutedText == true))
                .OrderBy(participant => participant.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            conversation.ShowsSpeakersFirst = _settings.ShowsSpeakersFirst;
            conversation.SetParticipants(participants);
            var isSilenced = participants.Any(participant => participant.AgentId == _selfId && participant.IsTextMuted);
            if (isSilenced && conversation.IsSilenced == false)
            {
                AddMessageTo(conversation, "System", Guid.Empty, "Your text chat has been muted by a moderator.", ChatMessageKind.System, markUnread: false, isOwn: false);
            }

            conversation.IsSilenced = isSilenced;
            OnPropertyChanged(nameof(CanSend));
            SendCommand.RaiseCanExecuteChanged();
        }

        /// <summary>LLFloaterIMContainer::isGroupModerator: the grid says who moderates a group chat.</summary>
        public bool CanModerateChat(ConversationViewModel conversation, Guid agentId)
        {
            return conversation.Kind == ConversationKind.Group
                && agentId != _selfId
                && conversation.Participants.Any(participant => participant.AgentId == _selfId && participant.IsModerator);
        }

        /// <summary>"Allow text chat" on and off (LLIMSpeakerMgr::toggleAllowTextChat). The list changes when the grid says so.</summary>
        public async Task SetParticipantTextMutedAsync(ConversationViewModel conversation, ChatParticipantViewModel participant, bool isMuted)
        {
            if (_session.Client is not { } client || CanModerateChat(conversation, participant.AgentId) == false)
            {
                return;
            }

            try
            {
                await client.Chat.MuteConferenceSpeakerAsync(conversation.TargetId, participant.AgentId, muteText: isMuted, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                StatusDetail = $"{participant.Name} may {(isMuted ? "no longer" : "again")} write in {conversation.Title}.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                StatusDetail = $"The moderation of {participant.Name} failed: {ErrorText.Describe(exception)}";
            }

            DiagnosticsHub.Record("chat-moderation", StatusDetail, new { group = conversation.TargetId, participant.AgentId, isMuted });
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

            return ResidentNameFor(agentId, agentId == Guid.Empty ? "Unknown participant" : agentId.ToString("D"));
        }

        private void AddConversation(ConversationViewModel conversation, bool select)
        {
            ForgetClosedChat(conversation);
            conversation.IsPinned = IsPinnedChat(conversation);
            Conversations.Insert(PlaceForConversation(conversation), conversation);
            NoteChatOpened(conversation);
            RestoreDraft(conversation);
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

            if (chat.Source == ChatSource.Object && ownerId == _selfId && chat.Kind is NearbyChatKind.Debug or NearbyChatKind.Owner)
            {
                _editorLink?.TakeScriptMessage(chat);
            }

            if (HandleScriptDebugChat(chat, ownerId))
            {
                return;
            }

            if (isSystem == false && IsHiddenChat(chat.Text, chat.SenderName, chat.Source == ChatSource.Object))
            {
                return;
            }

            if (chat.Source == ChatSource.Object
                && IsFlood(FloodKind.ObjectChat, ownerId == Guid.Empty ? chat.SourceId : ownerId, RlvFilterText(chat.SenderName, filterLocation: false)))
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
                if (_nearbyConversation.HidesLine(message) == false)
                {
                    AnnounceChatMessage(_nearbyConversation, sender, chat.SourceId, chat.Text, kind, senderKind, ownerId);
                }
            }

            // Nearby-chat bubbles sit above the speaking avatar (LLVOAvatar::addChat); object and
            // system chat stay in the chat history only.
            if (chat.Source == ChatSource.Agent)
            {
                // An emote has its name in the bubble and no "whispers:" before it (LLViewerChat::formatChatMsg)
                var isEmote = Emote.Is(chat.Text);
                AddChatBubble(
                    chat.SourceId,
                    Emote.WithName(sender, chat.Text),
                    chat.Kind == NearbyChatKind.Whisper && isEmote == false,
                    chat.Kind == NearbyChatKind.Shout && isEmote == false);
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
            if (_settings.AnnounceChat == false || (conversation.Kind == ConversationKind.Group && IsGroupQuiet(conversation.TargetId)))
            {
                return;
            }

            if (_settings.AnnounceOnlyWhenUnfocused && IsWindowActive)
            {
                return;
            }

            var message = ChatMessage.Create(
                TrueTime.Now,
                senderId,
                sender,
                text,
                kind,
                false,
                _settings,
                conversation.Title,
                senderKind,
                ownerId);
            AnnounceMessage(message);
        }

        private void AnnounceMessage(ChatMessage message, AnnouncementPriority priority = AnnouncementPriority.Polite)
        {
            // It is now: the time is only worth hearing in the transcript
            var text = message.TextToHear(_settings, _chatLinkNames);
            Announcer.Announce(text, priority, text);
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

            AnnounceMessage(message, urgent ? AnnouncementPriority.Assertive : AnnouncementPriority.Polite);
        }

        /// <summary>
        /// Second Life answers under the id of the person that was written to, "User not online" for example; only the name tells
        /// (llimprocessing.cpp:490).
        /// </summary>
        internal static bool IsFromSecondLife(InstantMessageReceivedEvent message) => message.SenderName.Trim() == SecondLifeName;

        private const string SecondLifeName = "Second Life";

        private void HandleInstantMessage(InstantMessageReceivedEvent message)
        {
            if (message.SenderId == _selfId || IsRlvInstantMessageQuery(message) == true)
            {
                return;
            }

            if (IsFromSecondLife(message) && message.SenderId != Guid.Empty)
            {
                // Not the person's words: nothing to answer by itself, and nothing unread
                AddMessageTo(GetOrCreateDirectConversation(message.SenderId, ResidentNameFor(message.SenderId, string.Empty), select: false), SecondLifeName, Guid.Empty, message.Text, ChatMessageKind.System, markUnread: false, isOwn: false);
                if (_settings.AnnounceInstantMessages && (_settings.AnnounceOnlyWhenUnfocused == false || IsWindowActive == false))
                {
                    Announcer.Announce(message.Text, AnnouncementPriority.Polite, message.Text);
                }

                return;
            }

            var senderName = ResidentNameFor(message.SenderId, message.SenderName);
            if (message.IsOffline == false && IsFlood(FloodKind.Message, message.SenderId, senderName))
            {
                return;
            }

            if (HoldsBack(message, senderName))
            {
                return;
            }

            var isNewConversation = HasConversation(ConversationKind.Direct, message.SenderId) == false;
            var conversation = GetOrCreateDirectConversation(message.SenderId, senderName, select: false);
            PlayNewConversationSound(isNewConversation && message.IsOffline == false, message.Text);
            if (message.NoticeId is not null)
            {
                // The grid put it there under the sender's name, as it does for scripted agents (llimprocessing.cpp:622-627)
                AddMessageTo(conversation, SecondLifeName, Guid.Empty, message.Text, ChatMessageKind.System, markUnread: false, isOwn: false);
                return;
            }

            var sender = message.IsOffline ? $"{senderName} (offline)" : senderName;
            AddMessageTo(
                conversation,
                sender,
                message.SenderId,
                message.IsOffline ? message.Text : RlvFilterIncomingInstantMessage(message.Text, message.SenderId),
                ChatMessageKind.Direct,
                markUnread: true,
                isOwn: false);
            if (message.IsOffline == false)
            {
                _ = AutoRespondAsync(message.SenderId, conversation);
            }

            if (_settings.AnnounceInstantMessages == false)
            {
                return;
            }

            if (_settings.AnnounceOnlyWhenUnfocused && IsWindowActive)
            {
                return;
            }

            var chatMessage = ChatMessage.Create(
                TrueTime.Now,
                message.SenderId,
                sender,
                message.Text,
                ChatMessageKind.Direct,
                false,
                _settings);
            AnnounceMessage(chatMessage);
        }

        /// <summary>Whether a group's chat is to leave the resident alone.</summary>
        public bool IsGroupQuiet(Guid groupId)
        {
            return _settings.QuietGroups.Contains(groupId)
                || (_settings.PausedGroups.TryGetValue(groupId, out var until) && until > TrueTime.UtcNow);
        }

        public static readonly IReadOnlyList<(string Label, TimeSpan Length)> GroupPauses =
        [
            ("an hour", TimeSpan.FromHours(1)),
            ("8 hours", TimeSpan.FromHours(8)),
        ];

        /// <summary>Quiet for a while: the chat comes back by itself.</summary>
        public void PauseGroup(Guid groupId, string name, TimeSpan length)
        {
            if (groupId == Guid.Empty || length <= TimeSpan.Zero)
            {
                return;
            }

            var until = TrueTime.UtcNow + length;
            _settings.QuietGroups.Remove(groupId);
            _settings.PausedGroups[groupId] = until;
            _settings.Save();
            DiagnosticsHub.Record("group-chat", "Group chat paused.", new { groupId, until });
            RefreshGroupStatus(groupId);
            Announcer.Announce($"{name}: group chat is quiet until {until.LocalDateTime:t}.", AnnouncementPriority.Polite);
        }

        /// <summary>
        /// Quiet: what the group says opens no conversation, and in an open one it is only shown. Kept on this computer; the
        /// resident stays in the group and can open its chat at any time.
        /// </summary>
        public void SetGroupQuiet(Guid groupId, string name, bool quiet)
        {
            if (groupId == Guid.Empty || IsGroupQuiet(groupId) == quiet)
            {
                return;
            }

            if (quiet)
            {
                _settings.QuietGroups.Add(groupId);
            }
            else
            {
                _settings.QuietGroups.Remove(groupId);
                _settings.PausedGroups.Remove(groupId);
            }

            _settings.Save();
            DiagnosticsHub.Record("group-chat", "Quiet group chat changed.", new { groupId, quiet });
            RefreshGroupStatus(groupId);
            Announcer.Announce(quiet ? $"{name}: group chat is quiet." : $"{name}: group chat is back.", AnnouncementPriority.Polite);
        }

        /// <summary>The session of a quiet group without a conversation: joined, but nothing of it is shown.</summary>
        private bool IsClosedQuietSession(Guid sessionId)
        {
            var groupId = _groupChatSessionIds.TryGetValue(sessionId, out var known) ? known : sessionId;
            return IsGroupQuiet(groupId) && HasConversation(ConversationKind.Group, groupId) == false;
        }

        internal void HandleGroupChat(GroupChatMessageEvent message)
        {
            if (message.SenderId == _selfId || IsHiddenChat(message.Text, message.SenderName, fromObject: false))
            {
                return;
            }

            var senderName = ResidentNameFor(message.SenderId, message.SenderName);
            var isNewConversation = HasConversation(ConversationKind.Group, message.GroupId) == false;
            if (isNewConversation && IsGroupQuiet(message.GroupId))
            {
                return;
            }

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
            if (message.SenderId == _selfId || IsHiddenChat(message.Text, message.SenderName, fromObject: false))
            {
                return;
            }

            var senderName = ResidentNameFor(message.SenderId, message.SenderName);
            var group = _groupMap.GetValueOrDefault(message.ConferenceId);
            if (group is null
                && _groupChatSessionIds.TryGetValue(message.ConferenceId, out var groupId) == true)
            {
                group = _groupMap.GetValueOrDefault(groupId);
            }

            if (group is not null)
            {
                if (IsGroupQuiet(group.GroupId) && HasConversation(ConversationKind.Group, group.GroupId) == false)
                {
                    return;
                }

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

            var senderName = ResidentNameFor(typing.SenderId, typing.SenderName);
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

        /// <summary>Takes the unsent line of a conversation out of the main window, for its own window.</summary>
        public string TakeDraft(ConversationViewModel conversation)
        {
            var isSelected = ReferenceEquals(SelectedConversation, conversation);
            var draft = isSelected ? InputText : conversation.Draft;
            conversation.Draft = string.Empty;
            if (isSelected)
            {
                SetInputWithoutTyping(string.Empty);
            }

            return draft;
        }

        /// <summary>The other way round, unless something else has been typed there since.</summary>
        public void ReturnDraft(ConversationViewModel conversation, string text)
        {
            if (ReferenceEquals(SelectedConversation, conversation) == false)
            {
                conversation.Draft = conversation.Draft.Length == 0 ? text : conversation.Draft;
            }
            else if (InputText.Length == 0)
            {
                SetInputWithoutTyping(text);
            }
        }

        /// <summary>A line changed in the box of a conversation's own window.</summary>
        public void NoteTyping(ConversationViewModel conversation, string text) => QueueTypingSignal(text, conversation);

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

            var now = TrueTime.UtcNow;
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
                    await client.Chat.SendTypingAsync(typing, _sessionLifetime.Token, _settings.PlayTypingAnimation).ConfigureAwait(true);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Typing indicators are best-effort.
            }
        }

        private void ApplyTalkAnimation()
        {
            if (_session.Client is { } client)
            {
                client.Chat.AnimatesSpeech = _settings.PlayTalkAnimation;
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
            if (_typingSent && TrueTime.UtcNow >= _typingStopAt)
            {
                _ = StopTypingAsync();
            }
        }

        /// <summary>"/roll 2d6" becomes the emote that says what fell. Null for any other text, also for dice that cannot be thrown.</summary>
        private static string? RollDice(string text)
        {
            return text.StartsWith("/roll", StringComparison.OrdinalIgnoreCase) && (text.Length == 5 || text[5] == ' ')
                ? Dice.Parse(text[5..])?.Throw()
                : null;
        }

        private async Task<bool> TryHandleLocalCommandAsync(string text, ConversationViewModel conversation)
        {
            if (!text.StartsWith('/'))
            {
                return false;
            }

            // An emote is chat, not a command: "/me waves" and "/me's hat" go out as typed
            if (Emote.Is(text))
            {
                return false;
            }

            var space = text.IndexOf(' ');
            var command = (space < 0 ? text[1..] : text[1..space]).ToLowerInvariant();
            var argument = space < 0 ? string.Empty : text[(space + 1)..].Trim();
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
                    AddLocalInfo(conversation, $"Region {RlvLocationText(RegionName)}, position {PositionText}.");
                    return true;
                case "region":
                    AddLocalInfo(conversation, $"Region {RlvLocationText(RegionName)}. Parcel {ParcelSummaryText}. Position {PositionText}.");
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
                    CloseOrLeave(conversation);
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
                        AddLocalInfo(conversation, "Usage: /tp Region/X/Y/Z, /tp home or /tp back.");
                        return true;
                    }

                    if (string.Equals(argument, "home", StringComparison.OrdinalIgnoreCase))
                    {
                        await GoHomeAsync().ConfigureAwait(true);
                    }
                    else if (string.Equals(argument, "back", StringComparison.OrdinalIgnoreCase))
                    {
                        await HandleBackCommandAsync(conversation).ConfigureAwait(true);
                    }
                    else
                    {
                        await TeleportToDestinationAsync(argument).ConfigureAwait(true);
                    }

                    return true;
                case "back":
                    await HandleBackCommandAsync(conversation).ConfigureAwait(true);
                    return true;
                case "height":
                    if (float.TryParse(argument, NumberStyles.Float, CultureInfo.InvariantCulture, out var height) == false
                        || height is not (>= 0 and <= 4096)
                        || _session.Client?.Avatar.Location is not { } standing)
                    {
                        AddLocalInfo(conversation, "Usage: /height metres, 0 to 4096. Teleports you straight up or down; 0 is the ground.");
                        return true;
                    }

                    await TeleportToWorldPointAsync(standing.Position with { Z = height }).ConfigureAwait(true);
                    return true;
                case "dd":
                    HandleDrawDistanceCommand(argument, conversation);
                    return true;
                case "timer":
                    AddLocalInfo(conversation, HandleTimerCommand(argument));
                    return true;
                case "sleeptimer":
                    AddLocalInfo(conversation, HandleSleepTimerCommand(argument));
                    return true;
                case "calc":
                    AddLocalInfo(conversation, Arithmetic.Evaluate(argument) is { } result
                        ? $"{argument} = {Arithmetic.Format(result)}"
                        : "Usage: /calc 2 * (3 + 4). It knows + - * / % ^, brackets, pi, sqrt, abs, round, sin, cos and tan.");
                    return true;
                case "roll":
                    // Dice that can be thrown went out as an emote
                    AddLocalInfo(conversation, $"Usage: /roll 2d6+1. Up to {Dice.MostDice} dice of up to {Dice.MostSides} sides; /roll alone is one die of six. Everyone in the conversation sees it.");
                    return true;
                case "face":
                    if (CompassHeading.Parse(argument) is not { } heading)
                    {
                        AddLocalInfo(conversation, "Usage: /face north, /face sw or /face 135. North is 0 and east is 90.");
                        return true;
                    }

                    await TurnToHeadingAsync(heading).ConfigureAwait(true);
                    AddLocalInfo(conversation, MovementStatus);
                    return true;
                case "map":
                    // Not waited for: the chat box stays free while the grid is asked
                    _ = HandleMapCommandAsync(argument, conversation);
                    return true;
                case "note":
                    HandleNoteCommand(argument, conversation);
                    return true;
                case "offer":
                    await HandleOfferCommandAsync(argument, conversation).ConfigureAwait(true);
                    return true;
                case "key":
                    _ = HandleKeyCommandAsync(argument, conversation);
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
                    await (argument.Equals("nearest", StringComparison.OrdinalIgnoreCase) ? SitOnNearestSeatAsync() : SitGroundAsync()).ConfigureAwait(true);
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

        private async Task HandleBackCommandAsync(ConversationViewModel conversation)
        {
            if (CanTeleportBack == false)
            {
                AddLocalInfo(conversation, "You have not teleported since you signed in.");
                return;
            }

            await TeleportBackAsync().ConfigureAwait(true);
        }

        private void HandleDrawDistanceCommand(string argument, ConversationViewModel conversation)
        {
            if (string.Equals(argument, "auto", StringComparison.OrdinalIgnoreCase))
            {
                WorldDrawDistance = 0;
            }
            else if (int.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var metres) && metres > 0)
            {
                WorldDrawDistance = metres;
            }
            else if (argument.Length > 0)
            {
                AddLocalInfo(conversation, "Usage: /dd metres (32 to 1024), or /dd auto to follow the graphics quality.");
                return;
            }

            AddLocalInfo(conversation, $"Draw distance is {EffectiveWorldDrawDistance:0} m{(WorldDrawDistance == 0 ? ", following the graphics quality" : string.Empty)}.");
        }

        private string GetCommandHelp()
        {
            return "Chat: /say text, /shout text, /whisper text. People: /im First Last [message], /reply text, /profile [name], /addfriend First Last, /offer First Last, /key First Last, /friends, /groups, /search query. Movement: /tp Region/X/Y/Z, /tp home, /map Region/X/Y/Z, /back, /height metres, /home, /sit, /sit nearest, /stand, /fly, /run, /jump, /face north|135. Gestures: /gestures, /gesture name|trigger|number. Status: /pos, /region, /who, /balance, /dd metres, /calc 2+3, /timer 10 tea, /sleeptimer 45, /roll 2d6, /note text, /clear, /next, /close, /help. Messages without a slash go to the selected conversation; a word matching an active gesture's trigger plays it.";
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
            return $"{Counted.Of(Friends.Count, "friend")}. {string.Join("; ", list)}{(Friends.Count > 40 ? "; and more." : ".")}";
        }

        private string BuildGroupsSummary()
        {
            if (Groups.Count == 0)
            {
                return "No groups are loaded yet.";
            }

            var list = Groups.Take(40).Select(group => group.IsActive ? $"{group.Name} (active)" : group.Name);
            return $"{Counted.Of(Groups.Count, "group")}: {string.Join("; ", list)}{(Groups.Count > 40 ? "; and more." : ".")}";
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
            if (resolved is null && tokens.Length > 1 && await ResolveResidentAsync(tokens[0]).ConfigureAwait(true) is { } newcomer)
            {
                // Accounts without a last name: "/im name hello there". The two words can also be a mistyped name, so what follows
                // goes only to somebody the user knows
                if (IsFriend(newcomer.Id) == false && HasDirectConversation(newcomer.Id) == false)
                {
                    AddLocalInfo(fallback, $"No resident named {nameQuery} was found, so nothing was sent. If you mean {newcomer.Name}, type /im {tokens[0]} and write to them there.");
                    return;
                }

                resolved = newcomer;
                message = string.Join(' ', tokens[1..]);
            }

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

            if (LatestMessageConversation() is not { } conversation)
            {
                AddLocalInfo(fallback, "There is no recent instant message to reply to.");
                return;
            }

            if (await SendPartsAsync(client, conversation, ChatParts.Split(argument), 0).ConfigureAwait(true))
            {
                conversation.MarkRead();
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

            RequestResidentProfile(target.Id, target.Name, isKnown: true);
        }

        /// <summary>"/map Ahern/10/20/30" shows a place, "/map First Last" a friend, "/map" where you are.</summary>
        private async Task HandleMapCommandAsync(string argument, ConversationViewModel conversation)
        {
            if (_session.Client is null)
            {
                return;
            }

            if (argument.Length == 0)
            {
                await FindResidentOnMapAsync(_selfId, SelfName).ConfigureAwait(true);
                return;
            }

            if (_friendMap.Values.FirstOrDefault(friend => string.Equals(friend.Name, argument, StringComparison.OrdinalIgnoreCase)) is { } found)
            {
                await FindResidentOnMapAsync(found.AgentId, found.Name).ConfigureAwait(true);
                return;
            }

            if (TryParseDestination(argument, out var regionName, out var position) == false)
            {
                AddLocalInfo(conversation, "Usage: /map Region/X/Y/Z, or /map and the name of a friend.");
                return;
            }

            if (await ShowPlaceOnMapAsync(regionName, position.X, position.Y, position.Z).ConfigureAwait(true) is { } problem)
            {
                AddLocalInfo(conversation, problem);
            }
        }

        /// <summary>Opens the world map at a place. Returns what went wrong, or null.</summary>
        public async Task<string?> ShowPlaceOnMapAsync(string regionName, float x, float y, float z)
        {
            if (_session.Client is not { } client)
            {
                return "Sign in first.";
            }

            try
            {
                var region = await client.Map.GetRegionAsync(regionName, _sessionLifetime.Token).ConfigureAwait(true);
                RequestMapFocus(new LandmarkTarget(region.Name, region.Name, RegionsClient.HandleFromGlobal(region.X * 256.0, region.Y * 256.0), region.X, region.Y, x, y, z));
                return null;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return $"{regionName} is not on the map: {ErrorText.Describe(exception)}";
            }
        }

        /// <summary>"/note text" writes down something about this place.</summary>
        private void HandleNoteCommand(string argument, ConversationViewModel conversation)
        {
            if (argument.Length == 0)
            {
                AddLocalInfo(conversation, "Usage: /note text. View, Notes shows what you wrote down.");
                return;
            }

            AddLocalInfo(conversation, AddNote(argument, isAboutHere: true) is not null
                ? "Written down. You are told about it when you come back to this region."
                : "Not written down: where you are is not known, or a restriction hides it.");
        }

        /// <summary>Offers a teleport by name, or to the other one in a private chat.</summary>
        private async Task HandleOfferCommandAsync(string argument, ConversationViewModel conversation)
        {
            if (argument.Length == 0 && conversation.Kind == ConversationKind.Direct)
            {
                await OfferTeleportToAsync(conversation.TargetId, conversation.Title).ConfigureAwait(true);
                return;
            }

            if (argument.Length == 0)
            {
                AddLocalInfo(conversation, "Usage: /offer First Last. In a private chat /offer alone will do.");
                return;
            }

            if (await ResolveResidentAsync(argument).ConfigureAwait(true) is not { } target)
            {
                AddLocalInfo(conversation, $"No resident named {argument} was found.");
                return;
            }

            await OfferTeleportToAsync(target.Id, target.Name).ConfigureAwait(true);
        }

        /// <summary>A name to a UUID, as scripts need it, or a UUID to a name.</summary>
        private async Task HandleKeyCommandAsync(string argument, ConversationViewModel conversation)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            if (Guid.TryParse(argument, out var id))
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    var name = await client.Names.ResolveAgentNameAsync(id, timeout.Token).ConfigureAwait(true);
                    AddLocalInfo(conversation, $"{id} is {RlvNameFor(id, name.FullName)}.");
                }
                catch (Exception) when (_sessionLifetime.IsCancellationRequested == false)
                {
                    AddLocalInfo(conversation, $"{id} is not a resident, or the grid did not answer.");
                }

                return;
            }

            if (argument.Length == 0 && conversation.Kind != ConversationKind.Direct)
            {
                AddLocalInfo(conversation, "Usage: /key First Last, or /key and a UUID. In a private chat /key alone is about the other one.");
                return;
            }

            if (argument.Length == 0)
            {
                AddLocalInfo(conversation, $"{conversation.Title}: {conversation.TargetId}");
                return;
            }

            AddLocalInfo(conversation, await ResolveResidentAsync(argument).ConfigureAwait(true) is { } target
                ? $"{target.Name}: {target.Id}"
                : $"No resident named {argument} was found.");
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

        /// <summary>Notes a gift in the chat with that person when one is open (LLGiveInventory::logInventoryOffer, llgiveinventory.cpp:312-346).</summary>
        internal void NoteGift(Guid agentId, string name, bool isFolder)
        {
            if (Conversations.FirstOrDefault(open => open.Kind == ConversationKind.Direct && open.TargetId == agentId) is { } conversation)
            {
                AddLocalInfo(conversation, $"You offered {(isFolder ? "the folder " : string.Empty)}\"{name}\".");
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
                name = RlvContactName(agentId, name);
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
                name = RlvContactName(agentId, name);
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

        /// <summary>The name a block list holds: the account's, not the one shown (callbackBlockPicked, llpanelblockedlist.cpp:245).</summary>
        private async Task<string> AccountNameAsync(SecondLifeClient client, Guid agentId, string fallback)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                return (await client.Names.ResolveAgentNameAsync(agentId, timeout.Token).ConfigureAwait(true)).FullName is { Length: > 0 } name ? name : fallback;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        /// <summary>The name of who owns an object that spoke. Objects often have the name of somebody else.</summary>
        internal async Task<string> OwnerNameAsync(Guid ownerId, string objectName)
        {
            var unknown = $"the owner of \"{objectName}\"";
            return _session.Client is { } client
                ? RlvNameFor(ownerId, await AccountNameAsync(client, ownerId, unknown).ConfigureAwait(true))
                : unknown;
        }

        public async Task BlockResidentAsync(Guid agentId, string name, bool confirm = true)
        {
            var client = _session.Client;
            if (client is null || agentId == Guid.Empty || agentId == _selfId)
            {
                return;
            }

            // The block list on the grid needs the real name, whatever is shown here
            var listedName = await AccountNameAsync(client, agentId, UnhiddenName(agentId, name)).ConfigureAwait(true);
            name = RlvContactName(agentId, name);
            if (confirm == true
                && ConfirmAsync is not null
                && !await ConfirmAsync("Block resident", $"Block {name}? You will no longer see their chat or instant messages, or what their objects say and ask.").ConfigureAwait(true))
            {
                return;
            }

            try
            {
                await client.Chat.AddServerMuteAsync(agentId, listedName, ObjectMuteType.Agent, 0, _sessionLifetime.Token).ConfigureAwait(true);
                ForgetTimedBlock(agentId);
                AddSystemMessage($"Blocked {name}.", ChatMessageKind.Notice);
                Announcer.Announce($"Blocked {name}.", AnnouncementPriority.Polite);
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
                if (ResidentNameMatch.Find(needle, search.Matches) is { } match)
                {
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
                var account = ResidentNameMatch.AccountName(needle);
                if (people.FirstOrDefault(candidate => ResidentNameMatch.AccountName(candidate.DisplayName) == account) is { } match)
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
