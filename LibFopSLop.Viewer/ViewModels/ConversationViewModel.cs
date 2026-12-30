using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public enum ConversationKind
    {
        Nearby,
        Direct,
        Group,
        Conference,
    }

    /// <summary>One participant row shown for a group or conference chat session.</summary>
    public sealed record ChatParticipantViewModel(Guid AgentId, string Name, bool IsModerator, bool IsTextMuted)
    {
        public string DisplayName => $"{Name}{(IsModerator ? " (moderator)" : string.Empty)}{(IsTextMuted ? " (text muted)" : string.Empty)}";
        public string AccessibleName => $"{Name}{(IsModerator ? ", moderator" : string.Empty)}{(IsTextMuted ? ", text muted" : string.Empty)}";
    }

    /// <summary>One chat tab: the nearby channel, an IM, a group session, or a conference.</summary>
    public sealed partial class ConversationViewModel : ObservableObject
    {
        private static readonly IBrush[] InitialBrushes =
        [
            new ImmutableSolidColorBrush(Color.Parse("#3D7DD8")),
            new ImmutableSolidColorBrush(Color.Parse("#25935F")),
            new ImmutableSolidColorBrush(Color.Parse("#B64E86")),
            new ImmutableSolidColorBrush(Color.Parse("#8E6BC8")),
            new ImmutableSolidColorBrush(Color.Parse("#2B8F98")),
            new ImmutableSolidColorBrush(Color.Parse("#C0611F")),
            new ImmutableSolidColorBrush(Color.Parse("#5E6B7A")),
        ];

        /// <summary>Most rows a transcript keeps; the oldest rows are dropped beyond this.</summary>
        public const int MaxTranscriptMessages = 1000;

        /// <summary>Most rows one history page may insert.</summary>
        public const int MaxHistoryPageMessages = 100;

        private static readonly TimeSpan HistoryDuplicateWindow = TimeSpan.FromMinutes(5);

        private readonly ChatMessageCollection _messages = new();
        private readonly ChatMessageCollection _displayMessages = new();
        private DispatcherTimer? _typingTimer;
        private string _title;
        private int _unreadCount;
        private bool _hasUnreadMention;
        private ChatMessage? _firstUnseen;
        private int _missedCount;
        private bool _hasMissedMention;
        private bool _isMissing;
        private string _draft = string.Empty;
        private string _typingText = string.Empty;
        private string _filterText = string.Empty;
        private bool _isSelected;
        private bool _historyLoaded;
        private bool _historyLoading;
        private bool _isParticipantsVisible;
        private bool _isSilenced;
        private bool _isPinned;
        private Bitmap? _avatarImage;
        private bool _avatarLoading;
        private bool _avatarImageAttempted;

        public override string ToString() => AccessibleTabName;

        public ConversationViewModel(ConversationKind kind, Guid targetId, string title)
        {
            Kind = kind;
            TargetId = targetId;
            _title = title;
            Participants = new ObservableCollection<ChatParticipantViewModel>();
        }

        public ConversationKind Kind { get; }

        /// <summary>Agent, group, or conference id. Empty for nearby chat.</summary>
        public Guid TargetId { get; }

        public Bitmap? AvatarImage
        {
            get => _avatarImage;
            private set
            {
                if (SetProperty(ref _avatarImage, value))
                {
                    OnPropertyChanged(nameof(HasAvatarImage));
                    OnPropertyChanged(nameof(HasNoAvatarImage));
                }
            }
        }

        public bool HasAvatarImage => AvatarImage is not null;
        public bool HasNoAvatarImage => AvatarImage is null;
        public string Initial => string.IsNullOrWhiteSpace(Title) ? "?" : Title.Trim()[..1].ToUpperInvariant();
        public IBrush InitialBrush => InitialBrushes[(TargetId.GetHashCode() & 0x7FFFFFFF) % InitialBrushes.Length];
        public string AvatarImageAlt => $"Picture for {Title}";

        /// <summary>The resident of an instant message chat; empty for others.</summary>
        public Guid PersonId => Kind == ConversationKind.Direct ? TargetId : Guid.Empty;

        /// <summary>Loads the group insignia or direct-message resident's profile picture.</summary>
        public async Task EnsureAvatarImageAsync(
            SecondLifeClient client,
            TextureImageService textures,
            CancellationToken token)
        {
            if (AvatarImage is not null || _avatarLoading || _avatarImageAttempted)
            {
                return;
            }

            _avatarLoading = true;
            _avatarImageAttempted = true;
            try
            {
                Guid imageId = Guid.Empty;
                if (Kind == ConversationKind.Direct)
                {
                    var profile = await client.Avatar.GetAgentProfileAsync(TargetId, token).ConfigureAwait(true);
                    imageId = profile.SlImageId;
                }
                else if (Kind == ConversationKind.Group)
                {
                    var profile = await client.Groups.GetProfileAsync(TargetId, token).ConfigureAwait(true);
                    imageId = profile.Settings.InsigniaId;
                }

                if (imageId != Guid.Empty)
                {
                    AvatarImage = await textures.GetTextureAsync(client, imageId, token, TextureImageService.RowDimension).ConfigureAwait(true);
                }
            }
            catch (Exception)
            {
                // The coloured initial remains when the image is unavailable.
            }
            finally
            {
                _avatarLoading = false;
            }
        }

        public ObservableCollection<ChatMessage> Messages => _messages;

        /// <summary>The messages currently shown, after the transcript find filter.</summary>
        public ObservableCollection<ChatMessage> DisplayMessages => _displayMessages;

        public ObservableCollection<ChatParticipantViewModel> Participants { get; }

        /// <summary>A group moderator has taken away the user's text chat here (llfloaterimsession.cpp:1051-1069).</summary>
        public bool IsSilenced
        {
            get => _isSilenced;
            set
            {
                if (SetProperty(ref _isSilenced, value))
                {
                    OnPropertyChanged(nameof(CanType));
                    OnPropertyChanged(nameof(InputHint));
                }
            }
        }

        /// <summary>Whether the chat stays at the top of the list (<see cref="MainViewModel.SetChatPinned"/>).</summary>
        public bool IsPinned
        {
            get => _isPinned;
            set
            {
                if (SetProperty(ref _isPinned, value))
                {
                    OnPropertyChanged(nameof(KindDescription));
                    OnPropertyChanged(nameof(AccessibleTabName));
                }
            }
        }

        /// <summary>Whether its own window is the one in front, so that what arrives is being read.</summary>
        public bool IsReadInOwnWindow { get; set; }

        public bool CanType => IsSilenced == false;
        public string InputHint => IsSilenced ? "Your text chat has been disabled by a group moderator." : string.Empty;

        public int ParticipantCount => Participants.Count;

        public bool HasParticipants => Participants.Count > 0;

        /// <summary>True when the grid named this resident a moderator of the chat.</summary>
        public bool IsModerator(Guid agentId)
        {
            return Participants.Any(participant => participant.AgentId == agentId && participant.IsModerator);
        }

        public bool HasChatHeader => Kind is ConversationKind.Group or ConversationKind.Conference or ConversationKind.Direct;

        /// <summary>The IM floater's Call button: p2p for an IM, the session's voice channel for a group or conference.</summary>
        public bool CanVoiceCall => Kind is ConversationKind.Direct or ConversationKind.Group or ConversationKind.Conference;

        /// <summary>The add-person button of the IM floater: an IM or a conference, never a group chat (canAddSelectedToChat).</summary>
        public bool CanAddPeople => Kind is ConversationKind.Direct or ConversationKind.Conference;

        public bool IsGroupChat => Kind == ConversationKind.Group;

        public string ParticipantsButtonText => $"Participants ({Participants.Count})";

        public bool IsParticipantsVisible
        {
            get => _isParticipantsVisible;
            set
            {
                if (SetProperty(ref _isParticipantsVisible, value))
                {
                    OnPropertyChanged(nameof(ShowParticipants));
                }
            }
        }

        public bool ShowParticipants => IsParticipantsVisible && HasParticipants;

        public bool HistoryLoaded => _historyLoaded;

        public bool TryBeginHistoryLoad()
        {
            if (_historyLoaded == true || _historyLoading == true)
            {
                return false;
            }

            _historyLoading = true;
            return true;
        }

        public void MarkHistoryLoaded()
        {
            _historyLoaded = true;
            _historyLoading = false;
        }

        /// <summary>True when a recent row already carries this sender and text, e.g. an invitation's first line.</summary>
        public bool ContainsRecentMessage(Guid senderId, string text, TimeSpan window)
        {
            var now = TrueTime.Now;
            // Newest rows first: a recent match is almost always near the end.
            for (var index = _messages.Count - 1; index >= 0; index--)
            {
                var message = _messages[index];
                if (message.SenderId == senderId
                    && string.Equals(message.Text, text, StringComparison.Ordinal)
                    && now - message.Timestamp < window)
                {
                    return true;
                }
            }

            return false;
        }

        public void SetParticipants(IEnumerable<ChatParticipantViewModel> participants)
        {
            Participants.Clear();
            foreach (var participant in participants)
            {
                Participants.Add(participant);
            }

            ShowParticipantRows();
            OnPropertyChanged(nameof(ParticipantCount));
            OnPropertyChanged(nameof(HasParticipants));
            OnPropertyChanged(nameof(ParticipantsButtonText));
            OnPropertyChanged(nameof(ShowParticipants));
        }

        /// <summary>
        /// Inserts older history before the live transcript, keeping the newest 100 rows and
        /// avoiding a history page that repeats a message already shown. The page lands as one
        /// collection reset so the transcript renders once.
        /// </summary>
        public void PrependHistory(IEnumerable<ChatMessage> history)
        {
            var incoming = history.TakeLast(MaxHistoryPageMessages).ToArray();
            if (incoming.Length > 0)
            {
                // Sender and text index of every row already shown (and every accepted history row),
                // with their timestamps, so each duplicate check is one lookup.
                var seen = new Dictionary<(Guid SenderId, string Text), List<DateTimeOffset>>();
                foreach (var existing in _messages)
                {
                    RememberHistoryKey(seen, existing);
                }

                var accepted = new List<ChatMessage>(incoming.Length);
                for (var index = incoming.Length - 1; index >= 0; index--)
                {
                    var message = incoming[index];
                    if (IsHistoryDuplicate(seen, message) == true)
                    {
                        continue;
                    }

                    accepted.Add(message);
                    RememberHistoryKey(seen, message);
                }

                if (accepted.Count > 0)
                {
                    accepted.Reverse();
                    var combined = new List<ChatMessage>(accepted.Count + _messages.Count);
                    combined.AddRange(accepted);
                    combined.AddRange(_messages);
                    if (combined.Count > _capacity)
                    {
                        combined.RemoveRange(0, combined.Count - _capacity);
                    }

                    _messages.ReplaceAll(combined);
                    _displayMessages.ReplaceAll(combined.Where(MatchesFilter).ToList());
                }
            }

            MarkHistoryLoaded();
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(LastMessagePreview));
        }

        public string FilterText
        {
            get => _filterText;
            set
            {
                if (SetProperty(ref _filterText, value))
                {
                    RebuildDisplayMessages();
                    OnPropertyChanged(nameof(IsFilterActive));
                    OnPropertyChanged(nameof(EmptyState));
                    OnPropertyChanged(nameof(TranscriptName));
                    OnPropertyChanged(nameof(IsEmpty));
                }
            }
        }

        public bool IsFilterActive => !string.IsNullOrWhiteSpace(FilterText);

        public string Title
        {
            get => _title;
            set
            {
                if (SetProperty(ref _title, value))
                {
                    OnPropertyChanged(nameof(ShownTitle));
                    OnPropertyChanged(nameof(TabHeader));
                    OnPropertyChanged(nameof(TranscriptName));
                    OnPropertyChanged(nameof(AccessibleTabName));
                    OnPropertyChanged(nameof(KindDescription));
                    OnPropertyChanged(nameof(InputLabel));
                    OnPropertyChanged(nameof(EmptyState));
                    OnPropertyChanged(nameof(Initial));
                    OnPropertyChanged(nameof(AvatarImageAlt));
                }
            }
        }

        /// <summary>The name of the saved transcript once the account name is known; see <see cref="Services.ChatLogNames"/>.</summary>
        internal string? LogName { get; set; }

        private string _label = string.Empty;

        /// <summary>
        /// The user's own name for the resident of a direct conversation. Kept apart from <see cref="Title"/>, which also
        /// names the saved transcript.
        /// </summary>
        public string Label
        {
            get => _label;
            set
            {
                if (SetProperty(ref _label, value))
                {
                    OnPropertyChanged(nameof(ShownTitle));
                    OnPropertyChanged(nameof(TabHeader));
                    OnPropertyChanged(nameof(AccessibleTabName));
                }
            }
        }

        public string ShownTitle => Label.Length > 0 ? $"{Label} ({Title})" : Title;

        public int UnreadCount
        {
            get => _unreadCount;
            private set
            {
                if (SetProperty(ref _unreadCount, value))
                {
                    OnPropertyChanged(nameof(HasUnread));
                    OnPropertyChanged(nameof(TabHeader));
                    OnPropertyChanged(nameof(AccessibleTabName));
                }
            }
        }

        public bool HasUnread => UnreadCount > 0;

        /// <summary>
        /// The first message that came while nobody was looking. It stays marked after you have come back, until you say
        /// something, open another chat, or miss another message.
        /// </summary>
        public ChatMessage? FirstUnseen
        {
            get => _firstUnseen;
            private set => SetProperty(ref _firstUnseen, value);
        }

        /// <summary>You are back at this chat; the next message you miss gets the mark.</summary>
        public void MarkSeen()
        {
            _isMissing = false;
            HasMissedMention = false;
            MissedCount = 0;
        }

        /// <summary>
        /// Messages that came into the open chat while another window was in front. They are not unread: the chat shows no
        /// number for them, but the taskbar does.
        /// </summary>
        public int MissedCount { get => _missedCount; private set => SetProperty(ref _missedCount, value); }

        /// <summary>One of the messages in <see cref="MissedCount"/> mentions you.</summary>
        public bool HasMissedMention { get => _hasMissedMention; set => SetProperty(ref _hasMissedMention, value); }

        private void NoteUnseen(ChatMessage message)
        {
            if (_isMissing == false)
            {
                _isMissing = true;
                FirstUnseen = message;
            }
        }

        /// <summary>An unread message mentions you: the row flashes in MentionFlashBgColor (llconversationview.cpp:306).</summary>
        public bool HasUnreadMention
        {
            get => _hasUnreadMention;
            set => SetProperty(ref _hasUnreadMention, value);
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (SetProperty(ref _isSelected, value) == false)
                {
                    return;
                }

                if (value == true)
                {
                    UnreadCount = 0;
                }
                else
                {
                    MarkSeen();
                    FirstUnseen = null;
                }
            }
        }

        /// <summary>What was sent here, to be called back into the chat box.</summary>
        public Models.SentLines SentLines { get; } = new();

        /// <summary>Who each "@Name" picked from the list stands for.</summary>
        public Dictionary<string, Guid> PickedMentions { get; } = new(StringComparer.Ordinal);

        /// <summary>The language others were last found to write here, from a translation; empty when unknown.</summary>
        public string SpokenLanguage { get; set; } = string.Empty;

        /// <summary>The language the user last had a line translated into here.</summary>
        public string DraftLanguage { get; set; } = string.Empty;

        /// <summary>What the user had written before it was translated, until it is put back or sent.</summary>
        public string UntranslatedDraft { get; set; } = string.Empty;

        public string Draft
        {
            get => _draft;
            set => SetProperty(ref _draft, value);
        }

        public string TypingText
        {
            get => _typingText;
            private set
            {
                if (SetProperty(ref _typingText, value))
                {
                    OnPropertyChanged(nameof(HasTyping));
                }
            }
        }

        public bool HasTyping => !string.IsNullOrEmpty(TypingText);

        public string TabHeader => UnreadCount > 0 ? $"{ShownTitle} ({UnreadCount} new)" : ShownTitle;

        public string AccessibleTabName => UnreadCount > 0
            ? $"{ShownTitle}, {(IsPinned ? "pinned, " : string.Empty)}{UnreadCount} unread messages"
            : $"{ShownTitle}, {(IsPinned ? "pinned, " : string.Empty)}no unread messages";

        public string TranscriptName
        {
            get
            {
                var name = Kind switch
                {
                    ConversationKind.Nearby => "Nearby chat transcript",
                    ConversationKind.Direct => $"Instant messages with {Title}",
                    ConversationKind.Group => $"Group chat in {Title}",
                    _ => $"Conference messages in {Title}",
                };
                name = HidesSenders ? $"{name}. {HiddenSendersText}" : name;
                return IsFilterActive ? $"{name}, filtered by {FilterText}" : name;
            }
        }

        public string KindDescription => Kind switch
        {
            ConversationKind.Nearby => "Nearby chat",
            ConversationKind.Direct => IsPinned ? "Instant messages, pinned" : "Instant messages",
            ConversationKind.Group => IsPinned ? "Group chat, pinned" : "Group chat",
            _ => "Conference",
        };

        public string InputLabel => Kind switch
        {
            ConversationKind.Nearby => "Message to nearby chat",
            ConversationKind.Direct => $"Message to {Title}",
            ConversationKind.Group => $"Message to group {Title}",
            _ => "Message to conference",
        };

        public string EmptyState => IsFilterActive
            ? $"No messages match {FilterText}."
            : HidesSenders && _messages.Count > 0 ? "Nothing to show. " + HiddenSendersText
            : Kind switch
            {
                ConversationKind.Nearby => "No nearby chat yet. Messages from people, objects, and the region appear here.",
                ConversationKind.Direct => $"No messages with {Title} yet. Type a message below to start.",
                ConversationKind.Group => $"No group chat in {Title} yet. Type a message below to start the session.",
                _ => $"No conference messages in {Title} yet.",
            };

        public bool IsEmpty => DisplayMessages.Count == 0;

        public void AddMessage(ChatMessage message, bool markUnread, bool isActive, bool updateTitleFromSender = false, bool isMissed = false, bool joinRepeats = false, Guid selfId = default)
        {
            NoteSpeaker(message);
            // Before the row is drawn, which happens when it is added
            if (isMissed == true)
            {
                NoteUnseen(message);
                if (isActive)
                {
                    MissedCount++;
                }
            }
            else if (message.IsOwn == true)
            {
                MarkSeen();
                FirstUnseen = null;
            }

            // Not into a line above the mark where the missed ones begin
            if (joinRepeats
                && _messages.Count > 0
                && ReferenceEquals(message, _firstUnseen) == false
                && FindRepeated(message, selfId) is { } repeated
                && message.TryJoin(repeated, selfId) is { } joined)
            {
                ReplaceMessage(repeated, joined);
            }
            else
            {
                _messages.Add(message);
                if (MatchesFilter(message))
                {
                    _displayMessages.Add(message);
                }

                TrimToCapacity();
            }

            OnPropertyChanged(nameof(IsEmpty));
            if (updateTitleFromSender && !string.IsNullOrWhiteSpace(message.SenderName) && !message.IsOwn)
            {
                Title = message.SenderName;
            }

            if (isActive == false && markUnread == true)
            {
                UnreadCount++;
            }

            OnPropertyChanged(nameof(LastMessagePreview));
        }

        /// <summary>
        /// The line this one of an object repeats: the last line, or one a little above it that has already come twice. Objects
        /// that say several lines in turn, or that shout over each other, would else fill the chat without ever repeating the last.
        /// </summary>
        private ChatMessage? FindRepeated(ChatMessage message, Guid selfId)
        {
            const int Reach = 12;
            var longest = TimeSpan.FromSeconds(30);
            if (message.TryJoin(_messages[^1], selfId) is not null)
            {
                return _messages[^1];
            }

            ChatMessage? found = null;
            for (var index = _messages.Count - 1; index >= Math.Max(0, _messages.Count - Reach); index--)
            {
                var earlier = _messages[index];
                if (earlier.SenderKind != ChatSenderKind.Object || message.Timestamp - earlier.Timestamp > longest)
                {
                    break;
                }

                if (message.TryJoin(earlier, selfId) is not null)
                {
                    if (found is not null || earlier.Repeats > 1)
                    {
                        return found ?? earlier;
                    }

                    found = earlier;
                }

                // Above the mark is what was already read
                if (ReferenceEquals(earlier, _firstUnseen))
                {
                    break;
                }
            }

            return null;
        }

        /// <summary>Shows another version of a line, for example with its translation. False when the line is gone.</summary>
        public bool ReplaceMessage(ChatMessage message, ChatMessage replacement)
        {
            var index = _messages.IndexOf(message);
            if (index < 0)
            {
                return false;
            }

            _messages[index] = replacement;
            if (ReferenceEquals(message, _firstUnseen))
            {
                _firstUnseen = replacement;
            }

            var shown = _displayMessages.IndexOf(message);
            if (shown >= 0)
            {
                _displayMessages[shown] = replacement;
            }

            OnPropertyChanged(nameof(LastMessagePreview));
            return true;
        }

        /// <summary>The oldest own line of this session with this text that is not marked yet: lines are given up in the order they were sent.</summary>
        public ChatMessage? FindUnconfirmed(string text)
        {
            var from = TrueTime.Now - TimeSpan.FromMinutes(1);
            return _messages.Reverse().TakeWhile(message => message.Timestamp >= from || message.IsOwn == false)
                .LastOrDefault(message => message is { IsOwn: true, IsHistory: false, IsUndelivered: false } && string.Equals(message.Text, text, StringComparison.Ordinal));
        }

        /// <summary>Takes a line away, for example one that was sent again.</summary>
        public void RemoveMessage(ChatMessage message)
        {
            if (_messages.Remove(message))
            {
                _displayMessages.Remove(message);
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(LastMessagePreview));
            }
        }

        public void MarkActive()
        {
            IsSelected = true;
            MarkRead();
        }

        public void MarkRead()
        {
            UnreadCount = 0;
            HasUnreadMention = false;
            MarkSeen();
        }

        public void SetTyping(string senderName, bool typing)
        {
            if (Kind == ConversationKind.Nearby)
            {
                return;
            }

            if (typing && !string.IsNullOrWhiteSpace(senderName))
            {
                TypingText = $"{senderName} is typing…";
                var timer = EnsureTypingTimer();
                timer.Stop();
                timer.Start();
            }
            else
            {
                _typingTimer?.Stop();
                TypingText = string.Empty;
            }
        }

        public void ClearTyping()
        {
            _typingTimer?.Stop();
            TypingText = string.Empty;
        }

        /// <summary>Created on first use so a conversation can be built without a UI dispatcher.</summary>
        private DispatcherTimer EnsureTypingTimer()
        {
            if (_typingTimer is { } existing)
            {
                return existing;
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                TypingText = string.Empty;
            };
            _typingTimer = timer;
            return timer;
        }

        public string LastMessagePreview => Messages.Count == 0
            ? string.Empty
            : Messages[^1].DisplayText.Length <= 90
                ? Messages[^1].DisplayText
                : Messages[^1].DisplayText[..90] + "…";

        /// <summary>Empty as when it was made, for another account.</summary>
        public void StartOver()
        {
            ClearTranscript();
            ClearTyping();
            FilterText = string.Empty;
            Draft = string.Empty;
            SentLines.Clear();
            SetParticipants([]);
            MarkRead();
            _historyLoaded = false;
            _historyLoading = false;
        }

        public void ClearTranscript()
        {
            Messages.Clear();
            DisplayMessages.Clear();
            // What the grid keeps can be shown again, from its end
            NoteOlder(null, HasOlder || (Kind == ConversationKind.Direct && OlderCursor is not null));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(LastMessagePreview));
        }

        private bool MatchesFilter(ChatMessage message)
        {
            return HidesLine(message) == false
                && (!IsFilterActive
                    || message.DisplayText.Contains(FilterText, StringComparison.CurrentCultureIgnoreCase)
                    || message.AccessibleText.Contains(FilterText, StringComparison.CurrentCultureIgnoreCase));
        }

        private void RebuildDisplayMessages()
        {
            // One reset instead of a clear plus one notification (and transcript update) per row.
            _displayMessages.ReplaceAll(_messages.Where(MatchesFilter).ToList());
        }

        /// <summary>Drops the oldest rows beyond <see cref="MaxTranscriptMessages"/>, or beyond what was asked for.</summary>
        private void TrimToCapacity()
        {
            while (_messages.Count > _capacity)
            {
                var oldest = _messages[0];
                _messages.RemoveAt(0);
                // The displayed rows are an ordered subset of all rows, so a dropped row that is
                // displayed is always the first displayed row.
                if (_displayMessages.Count > 0 && ReferenceEquals(_displayMessages[0], oldest) == true)
                {
                    _displayMessages.RemoveAt(0);
                }
            }
        }

        private static void RememberHistoryKey(
            Dictionary<(Guid SenderId, string Text), List<DateTimeOffset>> seen,
            ChatMessage message)
        {
            var key = (message.SenderId, message.Text);
            if (seen.TryGetValue(key, out var timestamps) == false)
            {
                timestamps = new List<DateTimeOffset>(1);
                seen[key] = timestamps;
            }

            timestamps.Add(message.Timestamp);
        }

        private static bool IsHistoryDuplicate(
            Dictionary<(Guid SenderId, string Text), List<DateTimeOffset>> seen,
            ChatMessage message)
        {
            if (seen.TryGetValue((message.SenderId, message.Text), out var timestamps) == false)
            {
                return false;
            }

            foreach (var timestamp in timestamps)
            {
                if (Math.Abs((timestamp - message.Timestamp).TotalMinutes) < HistoryDuplicateWindow.TotalMinutes)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>An observable list that can replace its whole contents with one reset notification.</summary>
        private sealed class ChatMessageCollection : ObservableCollection<ChatMessage>
        {
            public void ReplaceAll(IReadOnlyList<ChatMessage> items)
            {
                CheckReentrancy();
                Items.Clear();
                foreach (var item in items)
                {
                    Items.Add(item);
                }

                OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
                OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
                OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(
                    System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
            }
        }
    }
}
