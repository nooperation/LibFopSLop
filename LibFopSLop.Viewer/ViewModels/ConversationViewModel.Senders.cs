using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Whose lines nearby chat shows.</summary>
    public enum ShownSenders
    {
        Everyone,
        People,
        Objects,
    }

    /// <summary>Nearby chat without what objects say, or with nothing else. The other lines are kept and come back with one click.</summary>
    public sealed partial class ConversationViewModel
    {
        private ShownSenders _shownSenders;

        public ShownSenders ShownSenders
        {
            get => _shownSenders;
            set
            {
                if (SetProperty(ref _shownSenders, value))
                {
                    RebuildDisplayMessages();
                    OnPropertyChanged(nameof(ShownSendersIndex));
                    OnPropertyChanged(nameof(HidesSenders));
                    OnPropertyChanged(nameof(HiddenSendersText));
                    OnPropertyChanged(nameof(EmptyState));
                    OnPropertyChanged(nameof(TranscriptName));
                    OnPropertyChanged(nameof(IsEmpty));
                }
            }
        }

        public int ShownSendersIndex
        {
            get => (int)_shownSenders;
            set
            {
                if (value >= 0)
                {
                    ShownSenders = (ShownSenders)value;
                }
            }
        }

        public bool IsNearby => Kind == ConversationKind.Nearby;

        public bool HidesSenders => _shownSenders != ShownSenders.Everyone;

        public string HiddenSendersText => _shownSenders switch
        {
            ShownSenders.People => "Without what objects say.",
            ShownSenders.Objects => "Only what objects say.",
            _ => string.Empty,
        };

        /// <summary>Whether a line stays out of sight. The user's own lines and those of Second Life itself go with the people.</summary>
        public bool HidesLine(ChatMessage message) => _shownSenders switch
        {
            ShownSenders.People => message.IsFromObject,
            ShownSenders.Objects => message.IsFromObject == false,
            _ => false,
        };
    }
}
