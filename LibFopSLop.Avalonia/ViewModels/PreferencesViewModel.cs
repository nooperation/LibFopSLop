using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Editable copy of the persistent settings; applied only when the user confirms.</summary>
    public sealed class PreferencesViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private int _themeIndex;
        private int _nameFormatIndex;
        private int _scaleIndex;
        private bool _announceChat;
        private bool _announceInstantMessages;
        private bool _announceSystemMessages;
        private bool _announceNotifications;
        private bool _announceOnlyWhenUnfocused;
        private bool _announceRegionPresence;
        private bool _announceTypingIndicators;
        private bool _selfVoicing;
        private int _voiceIndex;
        private int _rate;
        private int _volume;
        private bool _showTimestamps;
        private bool _use24HourClock;
        private bool _showSeconds;
        private bool _autoScroll;
        private bool _sendTypingIndicators;
        private bool _logChat;
        private string _chatLogDirectory;
        private bool _speakSentMessages;
        private int _neighborRegionIndex;

        private static readonly double[] ScaleValues = [1.0, 1.25, 1.5, 1.75, 2.0];
        private static readonly int[] NeighborRegionValues = [0, 1, 2, 3, 4, 5, 6, 7, 8];

        public PreferencesViewModel(MainViewModel owner)
        {
            _owner = owner;
            var settings = owner.Settings;
            _themeIndex = (int)settings.Theme;
            _nameFormatIndex = (int)settings.NameFormat;
            _scaleIndex = IndexOfScale(settings.UiScale);
            _announceChat = settings.AnnounceChat;
            _announceInstantMessages = settings.AnnounceInstantMessages;
            _announceSystemMessages = settings.AnnounceSystemMessages;
            _announceNotifications = settings.AnnounceNotifications;
            _announceOnlyWhenUnfocused = settings.AnnounceOnlyWhenUnfocused;
            _announceRegionPresence = settings.AnnounceRegionPresence;
            _announceTypingIndicators = settings.AnnounceTypingIndicators;
            _selfVoicing = settings.SelfVoicing;
            _rate = settings.SelfVoicingRate;
            _volume = settings.SelfVoicingVolume;
            _showTimestamps = settings.ShowTimestamps;
            _use24HourClock = settings.Use24HourClock;
            _showSeconds = settings.ShowSeconds;
            _autoScroll = settings.AutoScrollTranscript;
            _sendTypingIndicators = settings.SendTypingIndicators;
            _logChat = settings.LogChat;
            _chatLogDirectory = settings.ResolvedChatLogDirectory;
            _speakSentMessages = settings.SpeakSentMessages;
            _neighborRegionIndex = Math.Clamp(settings.NeighborRegionLimit, 0, NeighborRegionValues.Length - 1);

            var voices = new List<string> { "(System default voice)" };
            voices.AddRange(AnnouncementService.GetInstalledVoices());
            Voices = voices;
            var remembered = Array.FindIndex(Voices.ToArray(), name =>
                string.Equals(name, settings.SelfVoicingVoice, StringComparison.OrdinalIgnoreCase));
            _voiceIndex = remembered <= 0 ? 0 : remembered;

            ThemeOptions = ["Follow system", "Light", "Dark", "High contrast"];
            NameFormatOptions = ["Legacy name (First Last)", "Display name (firstname.lastname)", "Display name only"];
            ScaleOptions = ["100%", "125%", "150%", "175%", "200%"];
            NeighborRegionOptions = ["None (current region only)", "1 region", "2 regions", "3 regions", "4 regions", "5 regions", "6 regions", "7 regions", "8 regions"];
            TestAnnouncementCommand = new RelayCommand(TestAnnouncement);
        }

        public IReadOnlyList<string> ThemeOptions { get; }
        public IReadOnlyList<string> NameFormatOptions { get; }
        public IReadOnlyList<string> ScaleOptions { get; }
        public IReadOnlyList<string> NeighborRegionOptions { get; }
        public IReadOnlyList<string> Voices { get; }
        public RelayCommand TestAnnouncementCommand { get; }

        public int ThemeIndex
        {
            get => _themeIndex;
            set => SetProperty(ref _themeIndex, value);
        }

        public int NameFormatIndex
        {
            get => _nameFormatIndex;
            set => SetProperty(ref _nameFormatIndex, value);
        }

        public int ScaleIndex
        {
            get => _scaleIndex;
            set => SetProperty(ref _scaleIndex, value);
        }

        public int NeighborRegionIndex
        {
            get => _neighborRegionIndex;
            set => SetProperty(ref _neighborRegionIndex, Math.Clamp(value, 0, NeighborRegionValues.Length - 1));
        }

        public bool AnnounceChat
        {
            get => _announceChat;
            set => SetProperty(ref _announceChat, value);
        }

        public bool AnnounceInstantMessages
        {
            get => _announceInstantMessages;
            set => SetProperty(ref _announceInstantMessages, value);
        }

        public bool AnnounceSystemMessages
        {
            get => _announceSystemMessages;
            set => SetProperty(ref _announceSystemMessages, value);
        }

        public bool AnnounceNotifications
        {
            get => _announceNotifications;
            set => SetProperty(ref _announceNotifications, value);
        }

        public bool AnnounceOnlyWhenUnfocused
        {
            get => _announceOnlyWhenUnfocused;
            set => SetProperty(ref _announceOnlyWhenUnfocused, value);
        }

        public bool AnnounceRegionPresence
        {
            get => _announceRegionPresence;
            set => SetProperty(ref _announceRegionPresence, value);
        }

        public bool AnnounceTypingIndicators
        {
            get => _announceTypingIndicators;
            set => SetProperty(ref _announceTypingIndicators, value);
        }

        public bool SelfVoicing
        {
            get => _selfVoicing;
            set => SetProperty(ref _selfVoicing, value);
        }

        public int VoiceIndex
        {
            get => _voiceIndex;
            set => SetProperty(ref _voiceIndex, value);
        }

        public int Rate
        {
            get => _rate;
            set => SetProperty(ref _rate, Math.Clamp(value, -10, 10));
        }

        public int Volume
        {
            get => _volume;
            set => SetProperty(ref _volume, Math.Clamp(value, 0, 100));
        }

        public bool ShowTimestamps
        {
            get => _showTimestamps;
            set => SetProperty(ref _showTimestamps, value);
        }

        public bool Use24HourClock
        {
            get => _use24HourClock;
            set => SetProperty(ref _use24HourClock, value);
        }

        public bool ShowSeconds
        {
            get => _showSeconds;
            set => SetProperty(ref _showSeconds, value);
        }

        public bool AutoScroll
        {
            get => _autoScroll;
            set => SetProperty(ref _autoScroll, value);
        }

        public bool SendTypingIndicators
        {
            get => _sendTypingIndicators;
            set => SetProperty(ref _sendTypingIndicators, value);
        }

        public bool LogChat
        {
            get => _logChat;
            set => SetProperty(ref _logChat, value);
        }

        public string ChatLogDirectory
        {
            get => _chatLogDirectory;
            set => SetProperty(ref _chatLogDirectory, value);
        }

        public bool SpeakSentMessages
        {
            get => _speakSentMessages;
            set => SetProperty(ref _speakSentMessages, value);
        }

        public void Apply()
        {
            var settings = _owner.Settings;
            settings.Theme = (ViewerTheme)Math.Clamp(ThemeIndex, 0, 3);
            settings.NameFormat = (ViewerNameFormat)Math.Clamp(NameFormatIndex, 0, 2);
            settings.UiScale = ScaleValues[Math.Clamp(ScaleIndex, 0, ScaleValues.Length - 1)];
            settings.NeighborRegionLimit = NeighborRegionValues[NeighborRegionIndex];
            settings.AnnounceChat = AnnounceChat;
            settings.AnnounceInstantMessages = AnnounceInstantMessages;
            settings.AnnounceSystemMessages = AnnounceSystemMessages;
            settings.AnnounceNotifications = AnnounceNotifications;
            settings.AnnounceOnlyWhenUnfocused = AnnounceOnlyWhenUnfocused;
            settings.AnnounceRegionPresence = AnnounceRegionPresence;
            settings.AnnounceTypingIndicators = AnnounceTypingIndicators;
            settings.SelfVoicing = SelfVoicing;
            settings.SelfVoicingVoice = VoiceIndex <= 0 ? string.Empty : Voices[VoiceIndex];
            settings.SelfVoicingRate = Rate;
            settings.SelfVoicingVolume = Volume;
            settings.SpeakSentMessages = SpeakSentMessages;
            settings.ShowTimestamps = ShowTimestamps;
            settings.Use24HourClock = Use24HourClock;
            settings.ShowSeconds = ShowSeconds;
            settings.AutoScrollTranscript = AutoScroll;
            settings.SendTypingIndicators = SendTypingIndicators;
            settings.LogChat = LogChat;
            var accountDefault = ViewerPaths.LogsDirectory(settings.PathAccountName);
            settings.ChatLogDirectory = string.Equals(ChatLogDirectory.Trim(), accountDefault, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : ChatLogDirectory;
            _owner.ApplyPreferences();
        }

        private void TestAnnouncement()
        {
            _owner.Announcer.Announce(
                "This is a FopSLop Viewer accessibility test. Chat and instant messages are announced here.",
                AnnouncementPriority.Polite);
        }

        private static int IndexOfScale(double scale)
        {
            for (var index = 0; index < ScaleValues.Length; index++)
            {
                if (Math.Abs(ScaleValues[index] - scale) < 0.01)
                {
                    return index;
                }
            }

            return 0;
        }
    }
}
