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
        public string DisplayName => IsModerator ? $"{Name} (moderator)" : Name;
        public string AccessibleName => $"{Name}{(IsModerator ? ", moderator" : string.Empty)}{(IsTextMuted ? ", text muted" : string.Empty)}";
    }

    /// <summary>One chat tab: the nearby channel, an IM, a group session, or a conference.</summary>
    public sealed class ConversationViewModel : ObservableObject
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

        private readonly DispatcherTimer _typingTimer;
        private string _title;
        private int _unreadCount;
        private string _draft = string.Empty;
        private string _typingText = string.Empty;
        private string _filterText = string.Empty;
        private bool _isSelected;
        private bool _historyLoaded;
        private bool _historyLoading;
        private bool _isParticipantsVisible;
        private Bitmap? _avatarImage;
        private bool _avatarLoading;
        private bool _avatarImageAttempted;

        public override string ToString() => AccessibleTabName;

        public ConversationViewModel(ConversationKind kind, Guid targetId, string title)
        {
            Kind = kind;
            TargetId = targetId;
            _title = title;
            Messages = new ObservableCollection<ChatMessage>();
            DisplayMessages = new ObservableCollection<ChatMessage>();
            Participants = new ObservableCollection<ChatParticipantViewModel>();
            _typingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _typingTimer.Tick += (_, _) =>
            {
                _typingTimer.Stop();
                TypingText = string.Empty;
            };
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
                    AvatarImage = await textures.GetTextureAsync(client, imageId, token).ConfigureAwait(true);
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

        public ObservableCollection<ChatMessage> Messages { get; }

        /// <summary>The messages currently shown, after the transcript find filter.</summary>
        public ObservableCollection<ChatMessage> DisplayMessages { get; }

        public ObservableCollection<ChatParticipantViewModel> Participants { get; }

        public int ParticipantCount => Participants.Count;

        public bool HasParticipants => Participants.Count > 0;

        public bool HasChatHeader => Kind is ConversationKind.Group or ConversationKind.Conference;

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
            var now = DateTimeOffset.Now;
            return Messages.Any(message =>
                message.SenderId == senderId
                && string.Equals(message.Text, text, StringComparison.Ordinal)
                && now - message.Timestamp < window);
        }

        public void SetParticipants(IEnumerable<ChatParticipantViewModel> participants)
        {
            Participants.Clear();
            foreach (var participant in participants)
            {
                Participants.Add(participant);
            }

            OnPropertyChanged(nameof(ParticipantCount));
            OnPropertyChanged(nameof(HasParticipants));
            OnPropertyChanged(nameof(ParticipantsButtonText));
            OnPropertyChanged(nameof(ShowParticipants));
        }

        /// <summary>
        /// Inserts older history before the live transcript, keeping the newest 100 rows and
        /// avoiding a history page that repeats a message already shown.
        /// </summary>
        public void PrependHistory(IEnumerable<ChatMessage> history)
        {
            var incoming = history.TakeLast(100).ToArray();
            for (var index = incoming.Length - 1; index >= 0; index--)
            {
                var message = incoming[index];
                var duplicate = Messages.Any(existing =>
                    existing.SenderId == message.SenderId
                    && string.Equals(existing.Text, message.Text, StringComparison.Ordinal)
                    && Math.Abs((existing.Timestamp - message.Timestamp).TotalMinutes) < 5);
                if (duplicate)
                {
                    continue;
                }

                Messages.Insert(0, message);
                if (MatchesFilter(message))
                {
                    DisplayMessages.Insert(0, message);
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

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (SetProperty(ref _isSelected, value) && value == true)
                {
                    UnreadCount = 0;
                }
            }
        }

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

        public string TabHeader => UnreadCount > 0 ? $"{Title} ({UnreadCount} new)" : Title;

        public string AccessibleTabName => UnreadCount > 0
            ? $"{Title}, {UnreadCount} unread messages"
            : $"{Title}, no unread messages";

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
                return IsFilterActive ? $"{name}, filtered by {FilterText}" : name;
            }
        }

        public string KindDescription => Kind switch
        {
            ConversationKind.Nearby => "Nearby chat",
            ConversationKind.Direct => "Instant messages",
            ConversationKind.Group => "Group chat",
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
            : Kind switch
            {
                ConversationKind.Nearby => "No nearby chat yet. Messages from people, objects, and the region appear here.",
                ConversationKind.Direct => $"No messages with {Title} yet. Type a message below to start.",
                ConversationKind.Group => $"No group chat in {Title} yet. Type a message below to start the session.",
                _ => $"No conference messages in {Title} yet.",
            };

        public bool IsEmpty => DisplayMessages.Count == 0;

        public void AddMessage(ChatMessage message, bool markUnread, bool isActive, bool updateTitleFromSender = false)
        {
            Messages.Add(message);
            if (MatchesFilter(message))
            {
                DisplayMessages.Add(message);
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

        public void MarkActive()
        {
            IsSelected = true;
            UnreadCount = 0;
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
                _typingTimer.Stop();
                _typingTimer.Start();
            }
            else
            {
                _typingTimer.Stop();
                TypingText = string.Empty;
            }
        }

        public void ClearTyping()
        {
            _typingTimer.Stop();
            TypingText = string.Empty;
        }

        public string LastMessagePreview => Messages.Count == 0
            ? string.Empty
            : Messages[^1].DisplayText.Length <= 90
                ? Messages[^1].DisplayText
                : Messages[^1].DisplayText[..90] + "…";

        public void ClearTranscript()
        {
            Messages.Clear();
            DisplayMessages.Clear();
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(LastMessagePreview));
        }

        private bool MatchesFilter(ChatMessage message)
        {
            return !IsFilterActive
                || message.DisplayText.Contains(FilterText, StringComparison.CurrentCultureIgnoreCase)
                || message.AccessibleText.Contains(FilterText, StringComparison.CurrentCultureIgnoreCase);
        }

        private void RebuildDisplayMessages()
        {
            DisplayMessages.Clear();
            foreach (var message in Messages)
            {
                if (MatchesFilter(message))
                {
                    DisplayMessages.Add(message);
                }
            }
        }
    }
}
