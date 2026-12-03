using System.Collections.ObjectModel;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.ViewModels
{
    public enum ConversationKind
    {
        Nearby,
        Direct,
        Group,
        Conference,
    }

    /// <summary>One chat tab: the nearby channel, an IM, a group session, or a conference.</summary>
    public sealed class ConversationViewModel : ObservableObject
    {
        private readonly DispatcherTimer _typingTimer;
        private string _title;
        private int _unreadCount;
        private string _draft = string.Empty;
        private string _typingText = string.Empty;
        private string _filterText = string.Empty;
        private bool _isSelected;

        public override string ToString() => AccessibleTabName;

        public ConversationViewModel(ConversationKind kind, Guid targetId, string title)
        {
            Kind = kind;
            TargetId = targetId;
            _title = title;
            Messages = new ObservableCollection<ChatMessage>();
            DisplayMessages = new ObservableCollection<ChatMessage>();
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

        public ObservableCollection<ChatMessage> Messages { get; }

        /// <summary>The messages currently shown, after the transcript find filter.</summary>
        public ObservableCollection<ChatMessage> DisplayMessages { get; }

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
