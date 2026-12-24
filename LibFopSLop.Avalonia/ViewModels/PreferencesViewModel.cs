using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Editable copy of the persistent settings; applied only when the user confirms.</summary>
    public sealed class PreferencesViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private ViewerColorPalette _lightColors;
        private ViewerColorPalette _darkColors;
        private ViewerColorPalette _highContrastColors;
        private ViewerColorPalette _customColors;
        private ViewerColorPalette _colorPalette;
        private int _colorThemeIndex;
        private string _colorErrorText = string.Empty;
        private int _themeIndex;
        private int _nameFormatIndex;
        private int _scaleIndex;
        private bool _announceChat;
        private bool _rlvEnabled;
        private bool _rlvShowCommands;
        private bool _rlvAnswerInstantMessageQueries;
        private bool _rlvSplitRedirectedChat;
        private bool _rlvRenameSharedItemsOnWear;
        private bool _rlvAllowOocChat;
        private bool _rlvShowEllipsis;
        private bool _rlvSharedWear;
        private bool _rlvForbidGiveToRlv;
        private bool _rlvNoSetEnv;
        private bool _rlvTemporaryAttachments;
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
        private bool _showScriptErrors;
        private bool _scriptErrorsInWindow;
        private bool _sendTypingIndicators;
        private bool _autoReplace;
        private bool _autocompleteGestures;
        private bool _logChat;
        private bool _lookAtHints;
        private bool _limitLookAtTarget;
        private bool _selectionHints;
        // Account privacy (panel_preferences_privacy.xml), read from the grid when the page opens.
        private bool _hideOnlineStatus;
        private bool _originalHideOnlineStatus;
        private bool _canEditOnlineStatus;
        private bool _showInSearch;
        private bool _originalShowInSearch;
        private bool _canEditShowInSearch;
        private string _privacyStatus = "Log in to change these settings.";
        private double _masterVolume;
        private double _uiVolume;
        private double _ambientVolume;
        private double _sfxVolume;
        private double _musicVolume;
        private double _mediaVolume;
        private bool _muteAudio;
        private bool _muteUi;
        private bool _muteAmbient;
        private bool _muteSounds;
        private bool _muteMusic;
        private bool _muteMedia;
        private bool _muteWhenMinimized;
        private bool _enableGestureSounds;
        private bool _enableCollisionSounds;
        private bool _playSoundNewConversation;
        private bool _playSoundChatMention;
        private string _chatAlertText = string.Empty;
        private bool _chatAlertSoundEnabled;
        private int _chatAlertSoundIndex;
        private bool _chatAlertHighlight;
        private bool _confirmWebLinks;
        private bool _enableVoiceChat;
        private double _voiceVolume;
        private bool _muteVoice;
        private int _voiceEarLocationIndex;
        private int _noiseSuppressionIndex;
        private bool _pushToTalkToggle;
        private bool _pttEnabled;
        private bool _voiceAgc;
        private bool _voiceEcho;
        private bool _voiceVisualizer;
        private bool _lipSync;
        private double _micVolume;
        private int _voiceInputIndex;
        private int _voiceOutputIndex;
        private readonly string[] _voiceInputIds;
        private readonly string[] _voiceOutputIds;
        private int _earLocationIndex;
        private string _chatLogDirectory;
        private string _doNotDisturbResponse;
        private bool _speakSentMessages;
        private int _neighborRegionIndex;
        private int _networkBandwidthIndex;
        private bool _qualityAuto;
        private int _worldRendererIndex;
        private int _nameTagModeIndex;
        private bool _useChatBubbles;
        private int _doubleClickActionIndex;
        private bool _avatarImpostors;
        private int _avatarComplexityIndex;
        private int _avatarComplexityModeIndex;
        private bool _colorizeJellyDolls;
        private int _volumeLodIndex;
        private bool _tonemap;
        private int _casSharpnessIndex;
        private int _antiAliasingIndex;
        private bool _depthOfField;
        private bool _screenSpaceReflections;
        private bool _switchToSharedEnvironment;

        private static readonly double[] ScaleValues = [1.0, 1.25, 1.5, 1.75, 2.0];
        private static readonly int[] NeighborRegionValues = [0, 1, 2, 3, 4, 5, 6, 7, 8];
        private static readonly int[] NetworkBandwidthValues = [500, 1000, 1500, 2000, 3000, 5000, 7500, 10000];
        private static readonly double[] VolumeLodValues = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];
        private static readonly double[] CasSharpnessValues = [0.0, 0.2, 0.4, 0.7, 1.0];
        private static readonly uint[] AvatarComplexityValues = [0u, 50_000u, 100_000u, 150_000u, 250_000u, 500_000u];

        public PreferencesViewModel(MainViewModel owner)
        {
            _owner = owner;
            var settings = owner.Settings;
            CanEditDoNotDisturbResponse = owner.RlvAllowsDoNotDisturbResponseEdit;
            _themeIndex = (int)settings.Theme;
            _nameFormatIndex = (int)settings.NameFormat;
            _scaleIndex = IndexOfScale(settings.UiScale);
            _announceChat = settings.AnnounceChat;
            _rlvEnabled = settings.RlvEnabled;
            _rlvShowCommands = settings.RlvShowCommands;
            _rlvAnswerInstantMessageQueries = settings.RlvAnswerInstantMessageQueries;
            _rlvSplitRedirectedChat = settings.RlvSplitRedirectedChat;
            _rlvRenameSharedItemsOnWear = settings.RlvRenameSharedItemsOnWear;
            _rlvAllowOocChat = settings.RlvAllowOocChat;
            _rlvShowEllipsis = settings.RlvShowEllipsis;
            _rlvSharedWear = settings.RlvSharedWear;
            _rlvForbidGiveToRlv = settings.RlvForbidGiveToRlv;
            _rlvNoSetEnv = settings.RlvNoSetEnv;
            _rlvTemporaryAttachments = settings.RlvTemporaryAttachments;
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
            _showScriptErrors = settings.ShowScriptErrors;
            _scriptErrorsInWindow = settings.ScriptErrorsInWindow;
            _sendTypingIndicators = settings.SendTypingIndicators;
            _autoReplace = settings.AutoReplace;
            _autocompleteGestures = settings.ChatAutocompleteGestures;
            _logChat = settings.LogChat;
            _doNotDisturbResponse = string.IsNullOrWhiteSpace(settings.DoNotDisturbResponse)
                ? MainViewModel.DefaultDoNotDisturbResponse
                : settings.DoNotDisturbResponse;
            _lookAtHints = settings.WorldLookAtHints;
            _limitLookAtTarget = settings.WorldLimitLookAtTarget;
            _selectionHints = settings.WorldSelectionHints;
            _masterVolume = Percent(settings.AudioLevelMaster);
            _uiVolume = Percent(settings.AudioLevelUi);
            _ambientVolume = Percent(settings.AudioLevelAmbient);
            _sfxVolume = Percent(settings.AudioLevelSfx);
            _musicVolume = Percent(settings.AudioLevelMusic);
            _mediaVolume = Percent(settings.AudioLevelMedia);
            _muteAudio = settings.MuteAudio;
            _muteUi = settings.MuteUi;
            _muteAmbient = settings.MuteAmbient;
            _muteSounds = settings.MuteSounds;
            _muteMusic = settings.MuteMusic;
            _muteMedia = settings.MuteMedia;
            _muteWhenMinimized = settings.MuteWhenMinimized;
            _enableGestureSounds = settings.EnableGestureSounds;
            _enableCollisionSounds = settings.EnableCollisionSounds;
            _playSoundNewConversation = settings.PlaySoundNewConversation;
            _playSoundChatMention = settings.PlaySoundChatMention;
            _chatAlertText = string.Join(Environment.NewLine, settings.ChatAlertTexts);
            _chatAlertSoundEnabled = settings.ChatAlertSoundEnabled;
            _chatAlertSoundIndex = Math.Max(0, Array.FindIndex(ChatAlertSounds, sound => sound.Id == settings.ChatAlertSound));
            _chatAlertHighlight = settings.ChatAlertHighlight;
            _confirmWebLinks = settings.ConfirmWebLinks;
            _earLocationIndex = Math.Clamp(settings.MediaSoundsEarLocation, 0, 1);
            _enableVoiceChat = settings.EnableVoiceChat;
            _voiceVolume = Percent(settings.AudioLevelVoice);
            _muteVoice = settings.MuteVoice;
            _voiceEarLocationIndex = Math.Clamp(settings.VoiceEarLocation, 0, 2);
            _noiseSuppressionIndex = Math.Clamp(settings.VoiceNoiseSuppressionLevel, 0, 4);
            _pushToTalkToggle = settings.PushToTalkToggle;
            _pttEnabled = settings.PttCurrentlyEnabled;
            _voiceAgc = settings.VoiceAutomaticGainControl;
            _voiceEcho = settings.VoiceEchoCancellation;
            _voiceVisualizer = settings.VoiceVisualizerEnabled;
            _lipSync = settings.LipSyncEnabled;
            _micVolume = Math.Round(Math.Clamp(settings.AudioLevelMic, 0, 2) * 100);
            (VoiceInputDevices, _voiceInputIds, _voiceInputIndex) = VoiceDeviceChoices(owner, input: true, settings.VoiceInputAudioDevice);
            (VoiceOutputDevices, _voiceOutputIds, _voiceOutputIndex) = VoiceDeviceChoices(owner, input: false, settings.VoiceOutputAudioDevice);
            _chatLogDirectory = settings.ResolvedChatLogDirectory;
            _speakSentMessages = settings.SpeakSentMessages;
            _neighborRegionIndex = Math.Clamp(settings.NeighborRegionLimit, 0, NeighborRegionValues.Length - 1);
            _networkBandwidthIndex = NearestBandwidthIndex(settings.NetworkBandwidthKbps);
            _qualityAuto = settings.WorldQualityAuto;
            _worldRendererIndex = settings.WorldHudOnly ? 1 : 0;
            _nameTagModeIndex = settings.WorldShowNameTags ? (settings.WorldBriefNameTags ? 2 : 1) : 0;
            _useChatBubbles = settings.WorldUseChatBubbles;
            _doubleClickActionIndex = Math.Clamp(settings.WorldDoubleClickAction, 0, 2);
            _avatarImpostors = settings.WorldAvatarImpostors;
            _avatarComplexityIndex = NearestAvatarComplexityIndex(settings.WorldAvatarMaxComplexity);
            _avatarComplexityModeIndex = Math.Clamp((int)settings.WorldAvatarComplexityMode, 0, 2);
            _colorizeJellyDolls = settings.WorldAvatarColorizeJellyDolls;
            _volumeLodIndex = NearestVolumeLodIndex(settings.WorldVolumeLodBias);
            _tonemap = settings.WorldTonemap;
            GameControl = new GameControlPreferencesViewModel(settings.GameControl);
            _casSharpnessIndex = NearestCasSharpnessIndex(settings.WorldCasSharpness);
            _antiAliasingIndex = Math.Clamp(settings.WorldAntiAliasing, 0, 2);
            _depthOfField = settings.WorldDepthOfField;
            _screenSpaceReflections = settings.WorldScreenSpaceReflections;
            _switchToSharedEnvironment = settings.SwitchToSharedEnvironmentAfterTeleport;

            var voices = new List<string> { "(System default voice)" };
            voices.AddRange(AnnouncementService.GetInstalledVoices());
            Voices = voices;
            var remembered = Array.FindIndex(Voices.ToArray(), name =>
                string.Equals(name, settings.SelfVoicingVoice, StringComparison.OrdinalIgnoreCase));
            _voiceIndex = remembered <= 0 ? 0 : remembered;

            _lightColors = (settings.LightColors ?? ViewerColorPalette.CreateLight()).Clone();
            _darkColors = (settings.DarkColors ?? ViewerColorPalette.CreateDark()).Clone();
            _highContrastColors = (settings.HighContrastColors ?? ViewerColorPalette.CreateHighContrast()).Clone();
            _customColors = (settings.CustomColors ?? ViewerColorPalette.CreateCustom()).Clone();
            _colorThemeIndex = InitialColorThemeIndex(settings);
            _colorPalette = PaletteForColorIndex(_colorThemeIndex);

            ThemeOptions = ["Follow system", "Light", "Dark", "High contrast", "Custom"];
            ColorThemeOptions = ["Light", "Dark", "High contrast", "Custom"];
            NameFormatOptions = ["Legacy name (First Last)", "Display name (firstname.lastname)", "Display name only"];
            ScaleOptions = ["100%", "125%", "150%", "175%", "200%"];
            NeighborRegionOptions = ["None (current region only)", "1 region", "2 regions", "3 regions", "4 regions", "5 regions", "6 regions", "7 regions", "8 regions"];
            NetworkBandwidthOptions = ["500 Kbps", "1000 Kbps", "1500 Kbps", "2000 Kbps", "3000 Kbps (default)", "5000 Kbps", "7500 Kbps", "10000 Kbps"];
            VolumeLodOptions = ["0.5× (lowest detail)", "0.75× (reduced)", "1× (default)", "1.25× (higher)", "1.5× (high)", "2× (highest)"];
            CasSharpnessOptions = ["Off (default)", "Low (0.2)", "Official (0.4)", "High (0.7)", "Maximum (1.0)"];
            AvatarComplexityOptions = ["Unlimited (default)", "50,000", "100,000", "150,000", "250,000", "500,000"];
            AvatarComplexityModeOptions = ["Everyone", "Always show friends", "Only show friends"];
            DoubleClickActionOptions = ["No action (default)", "Move to clicked point", "Teleport to clicked point"];
            TestAnnouncementCommand = new RelayCommand(TestAnnouncement);
            ResetColorPaletteCommand = new RelayCommand(ResetColorPalette);
            LoadColorRows();
        }

        public IReadOnlyList<string> ThemeOptions { get; }
        public IReadOnlyList<string> ColorThemeOptions { get; }
        public IReadOnlyList<string> NameFormatOptions { get; }
        public IReadOnlyList<string> ScaleOptions { get; }
        public IReadOnlyList<string> NeighborRegionOptions { get; }
        public IReadOnlyList<string> NetworkBandwidthOptions { get; }
        public IReadOnlyList<string> VolumeLodOptions { get; }
        public IReadOnlyList<string> CasSharpnessOptions { get; }
        public IReadOnlyList<string> AvatarComplexityOptions { get; }
        public IReadOnlyList<string> AvatarComplexityModeOptions { get; }

        /// <summary>The official Move preferences "Double click on land" choices (walk_to/teleport_to).</summary>
        public IReadOnlyList<string> DoubleClickActionOptions { get; }
        public IReadOnlyList<string> Voices { get; }
        public RelayCommand TestAnnouncementCommand { get; }
        public RelayCommand ResetColorPaletteCommand { get; }
        public ObservableCollection<ColorSettingViewModel> ChatTextColorRows { get; } = [];
        public ObservableCollection<ColorSettingViewModel> ChatSenderColorRows { get; } = [];
        public ObservableCollection<ColorSettingViewModel> ChatBackgroundColorRows { get; } = [];
        public ObservableCollection<ColorSettingViewModel> InterfaceColorRows { get; } = [];

        public int ThemeIndex
        {
            get => _themeIndex;
            set
            {
                if (SetProperty(ref _themeIndex, value) == false)
                {
                    return;
                }

                var target = (ViewerTheme)Math.Clamp(value, 0, 4) switch
                {
                    ViewerTheme.Light => 0,
                    ViewerTheme.Dark => 1,
                    ViewerTheme.HighContrast => 2,
                    ViewerTheme.Custom => 3,
                    _ => -1,
                };
                if (target >= 0 && target != _colorThemeIndex)
                {
                    ColorThemeIndex = target;
                }
            }
        }

        public int ColorThemeIndex
        {
            get => _colorThemeIndex;
            set
            {
                var next = Math.Clamp(value, 0, 3);
                if (SetProperty(ref _colorThemeIndex, next) == false)
                {
                    return;
                }

                CommitColorRows();
                ColorErrorText = string.Empty;
                _colorPalette = PaletteForColorIndex(next);
                LoadColorRows();
            }
        }

        public string ColorErrorText
        {
            get => _colorErrorText;
            private set
            {
                if (SetProperty(ref _colorErrorText, value))
                {
                    OnPropertyChanged(nameof(HasColorError));
                }
            }
        }

        public bool HasColorError => ColorErrorText.Length > 0;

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

        public int NetworkBandwidthIndex
        {
            get => _networkBandwidthIndex;
            set => SetProperty(ref _networkBandwidthIndex, Math.Clamp(value, 0, NetworkBandwidthValues.Length - 1));
        }

        public bool QualityAuto
        {
            get => _qualityAuto;
            set => SetProperty(ref _qualityAuto, value);
        }

        /// <summary>World view renderer: 0 full world, 1 HUD attachments only (<see cref="ViewerSettings.WorldHudOnly"/>).</summary>
        public int WorldRendererIndex
        {
            get => _worldRendererIndex;
            set => SetProperty(ref _worldRendererIndex, Math.Clamp(value, 0, 1));
        }

        public IReadOnlyList<string> WorldRendererOptions { get; } = ["Full world", "HUD attachments only"];

        /// <summary>AvatarNameTagMode: 0 Off, 1 On, 2 Show briefly (panel_preferences_general.xml:244-269).</summary>
        public int NameTagModeIndex
        {
            get => _nameTagModeIndex;
            set => SetProperty(ref _nameTagModeIndex, Math.Clamp(value, 0, 2));
        }

        public IReadOnlyList<string> NameTagModeOptions { get; } = ["Off", "On", "Show briefly"];

        public bool UseChatBubbles
        {
            get => _useChatBubbles;
            set => SetProperty(ref _useChatBubbles, value);
        }

        /// <summary>0 no action (official default), 1 walk to the clicked point, 2 teleport to it.</summary>
        public int DoubleClickActionIndex
        {
            get => _doubleClickActionIndex;
            set => SetProperty(ref _doubleClickActionIndex, Math.Clamp(value, 0, 2));
        }

        /// <summary>Use cached billboard impostors for distant remote avatars.</summary>
        public bool AvatarImpostors
        {
            get => _avatarImpostors;
            set => SetProperty(ref _avatarImpostors, value);
        }

        /// <summary>Complexity limit above which remote avatars render as jelly dolls (0 = unlimited).</summary>
        public int AvatarComplexityIndex
        {
            get => _avatarComplexityIndex;
            set => SetProperty(ref _avatarComplexityIndex, Math.Clamp(value, 0, AvatarComplexityValues.Length - 1));
        }

        /// <summary>Opt-in COLORIZE_JELLYDOLLS look: UUID spectrum instead of the official grey.</summary>
        public bool ColorizeJellyDolls
        {
            get => _colorizeJellyDolls;
            set => SetProperty(ref _colorizeJellyDolls, value);
        }

        /// <summary>RenderAvatarComplexityMode: 0 everyone, 1 always show friends, 2 only show friends.</summary>
        public int AvatarComplexityModeIndex
        {
            get => _avatarComplexityModeIndex;
            set => SetProperty(ref _avatarComplexityModeIndex, Math.Clamp(value, 0, 2));
        }

        public int VolumeLodIndex
        {
            get => _volumeLodIndex;
            set => SetProperty(ref _volumeLodIndex, Math.Clamp(value, 0, VolumeLodValues.Length - 1));
        }

        /// <summary>HDR scene target with exposure and ACES Hill tone mapping (official post pipeline).</summary>
        public bool Tonemap
        {
            get => _tonemap;
            set => SetProperty(ref _tonemap, value);
        }

        /// <summary>Official RenderCASSharpness posts the HDR tonemap result through contrast-adaptive sharpening.</summary>
        public int CasSharpnessIndex
        {
            get => _casSharpnessIndex;
            set => SetProperty(ref _casSharpnessIndex, Math.Clamp(value, 0, CasSharpnessValues.Length - 1));
        }

        /// <summary>Official RenderFSAAType: none, FXAA or SMAA applied after the tone-mapped post chain.</summary>
        public int AntiAliasingIndex
        {
            get => _antiAliasingIndex;
            set => SetProperty(ref _antiAliasingIndex, Math.Clamp(value, 0, 2));
        }

        public IReadOnlyList<string> AntiAliasingOptions { get; } = ["None", "FXAA", "SMAA"];

        /// <summary>Official RenderDepthOfField: camera-focused circle-of-confusion and bokeh blur.</summary>
        public bool DepthOfField
        {
            get => _depthOfField;
            set => SetProperty(ref _depthOfField, value);
        }

        /// <summary>Official RenderScreenSpaceReflections: previous-frame screen-space glossy reflections.</summary>
        public bool ScreenSpaceReflections
        {
            get => _screenSpaceReflections;
            set => SetProperty(ref _screenSpaceReflections, value);
        }

        /// <summary>SwitchToSharedEnvAfterTeleport: a teleport drops the personal environment.</summary>
        public bool SwitchToSharedEnvironment
        {
            get => _switchToSharedEnvironment;
            set => SetProperty(ref _switchToSharedEnvironment, value);
        }

        /// <summary>RestrainedLove (RLV) support for scripts in objects the user owns.</summary>
        public bool RlvEnabled
        {
            get => _rlvEnabled;
            set => SetProperty(ref _rlvEnabled, value);
        }

        public bool RlvShowCommands
        {
            get => _rlvShowCommands;
            set => SetProperty(ref _rlvShowCommands, value);
        }

        public bool RlvAnswerInstantMessageQueries
        {
            get => _rlvAnswerInstantMessageQueries;
            set => SetProperty(ref _rlvAnswerInstantMessageQueries, value);
        }

        public bool RlvSplitRedirectedChat
        {
            get => _rlvSplitRedirectedChat;
            set => SetProperty(ref _rlvSplitRedirectedChat, value);
        }

        public bool RlvRenameSharedItemsOnWear
        {
            get => _rlvRenameSharedItemsOnWear;
            set => SetProperty(ref _rlvRenameSharedItemsOnWear, value);
        }

        public bool RlvAllowOocChat
        {
            get => _rlvAllowOocChat;
            set => SetProperty(ref _rlvAllowOocChat, value);
        }

        public bool RlvShowEllipsis
        {
            get => _rlvShowEllipsis;
            set => SetProperty(ref _rlvShowEllipsis, value);
        }

        public bool RlvSharedWear
        {
            get => _rlvSharedWear;
            set => SetProperty(ref _rlvSharedWear, value);
        }

        public bool RlvForbidGiveToRlv
        {
            get => _rlvForbidGiveToRlv;
            set => SetProperty(ref _rlvForbidGiveToRlv, value);
        }

        public bool RlvNoSetEnv
        {
            get => _rlvNoSetEnv;
            set => SetProperty(ref _rlvNoSetEnv, value);
        }

        public bool RlvTemporaryAttachments
        {
            get => _rlvTemporaryAttachments;
            set => SetProperty(ref _rlvTemporaryAttachments, value);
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

        public bool ShowScriptErrors
        {
            get => _showScriptErrors;
            set => SetProperty(ref _showScriptErrors, value);
        }

        public bool ScriptErrorsInWindow
        {
            get => _scriptErrorsInWindow;
            set => SetProperty(ref _scriptErrorsInWindow, value);
        }

        public bool SendTypingIndicators
        {
            get => _sendTypingIndicators;
            set => SetProperty(ref _sendTypingIndicators, value);
        }

        public bool AutoReplace
        {
            get => _autoReplace;
            set => SetProperty(ref _autoReplace, value);
        }

        public bool AutocompleteGestures
        {
            get => _autocompleteGestures;
            set => SetProperty(ref _autocompleteGestures, value);
        }

        // Sound & Media (panel_preferences_sound.xml): levels are shown as 0-100.
        public double MasterVolume { get => _masterVolume; set => SetProperty(ref _masterVolume, value); }
        public double UiVolume { get => _uiVolume; set => SetProperty(ref _uiVolume, value); }
        public double AmbientVolume { get => _ambientVolume; set => SetProperty(ref _ambientVolume, value); }
        public double SfxVolume { get => _sfxVolume; set => SetProperty(ref _sfxVolume, value); }
        public double MusicVolume { get => _musicVolume; set => SetProperty(ref _musicVolume, value); }
        public double MediaVolume { get => _mediaVolume; set => SetProperty(ref _mediaVolume, value); }
        public bool MuteAudio { get => _muteAudio; set => SetProperty(ref _muteAudio, value); }
        public bool MuteUi { get => _muteUi; set => SetProperty(ref _muteUi, value); }
        public bool MuteAmbient { get => _muteAmbient; set => SetProperty(ref _muteAmbient, value); }
        public bool MuteSounds { get => _muteSounds; set => SetProperty(ref _muteSounds, value); }
        public bool MuteMusic { get => _muteMusic; set => SetProperty(ref _muteMusic, value); }
        public bool MuteMedia { get => _muteMedia; set => SetProperty(ref _muteMedia, value); }
        public bool MuteWhenMinimized { get => _muteWhenMinimized; set => SetProperty(ref _muteWhenMinimized, value); }
        public bool EnableGestureSounds { get => _enableGestureSounds; set => SetProperty(ref _enableGestureSounds, value); }
        public bool EnableCollisionSounds { get => _enableCollisionSounds; set => SetProperty(ref _enableCollisionSounds, value); }
        public bool PlaySoundNewConversation { get => _playSoundNewConversation; set => SetProperty(ref _playSoundNewConversation, value); }

        public bool PlaySoundChatMention { get => _playSoundChatMention; set => SetProperty(ref _playSoundChatMention, value); }

        private static readonly (string Name, Guid Id)[] ChatAlertSounds =
        [
            ("Alert", Audio.SoundIds.UiAlert),
            ("Mention", Audio.SoundIds.UiChatMention),
            ("New conversation", Audio.SoundIds.UiNewIncomingImSession),
            ("Start of an IM", Audio.SoundIds.UiStartIm),
            ("Money received", Audio.SoundIds.UiMoneyChangeUp),
            ("Money spent", Audio.SoundIds.UiMoneyChangeDown),
            ("Region restart warning", Audio.SoundIds.UiRestart),
        ];

        /// <summary>The chat alert texts, one on each line.</summary>
        public string ChatAlertText { get => _chatAlertText; set => SetProperty(ref _chatAlertText, value); }
        public bool ChatAlertSoundEnabled { get => _chatAlertSoundEnabled; set => SetProperty(ref _chatAlertSoundEnabled, value); }
        public IReadOnlyList<string> ChatAlertSoundOptions { get; } = [.. ChatAlertSounds.Select(sound => sound.Name)];
        public int ChatAlertSoundIndex { get => _chatAlertSoundIndex; set => SetProperty(ref _chatAlertSoundIndex, value); }
        public bool ChatAlertHighlight { get => _chatAlertHighlight; set => SetProperty(ref _chatAlertHighlight, value); }
        public bool ConfirmWebLinks { get => _confirmWebLinks; set => SetProperty(ref _confirmWebLinks, value); }

        public void PlayChatAlertSample() => _owner.PlayUiSound(ChatAlertSounds[Math.Clamp(ChatAlertSoundIndex, 0, ChatAlertSounds.Length - 1)].Id);

        // Voice (panel_preferences_voice.xml and panel_sound_devices.xml).
        public bool EnableVoiceChat { get => _enableVoiceChat; set => SetProperty(ref _enableVoiceChat, value); }
        public double VoiceVolume { get => _voiceVolume; set => SetProperty(ref _voiceVolume, value); }
        public bool MuteVoice { get => _muteVoice; set => SetProperty(ref _muteVoice, value); }

        /// <summary>VoiceEarLocation: camera (0), avatar (1), or avatar position with camera rotation (2, settings only).</summary>
        public int VoiceEarLocationIndex { get => _voiceEarLocationIndex; set => SetProperty(ref _voiceEarLocationIndex, value); }
        public IReadOnlyList<string> VoiceEarLocationOptions { get; } = ["Camera position", "Avatar position", "Avatar position, camera direction"];

        /// <summary>VoiceNoiseSuppressionLevel 0-4.</summary>
        public int NoiseSuppressionIndex { get => _noiseSuppressionIndex; set => SetProperty(ref _noiseSuppressionIndex, value); }
        public IReadOnlyList<string> NoiseSuppressionOptions { get; } = ["Off", "Low", "Moderate", "High", "Max"];
        public bool PushToTalkToggle { get => _pushToTalkToggle; set => SetProperty(ref _pushToTalkToggle, value); }
        public bool PttEnabled { get => _pttEnabled; set => SetProperty(ref _pttEnabled, value); }
        public bool VoiceAutomaticGainControl { get => _voiceAgc; set => SetProperty(ref _voiceAgc, value); }

        public bool VoiceEchoCancellation { get => _voiceEcho; set => SetProperty(ref _voiceEcho, value); }
        public bool VoiceVisualizerEnabled { get => _voiceVisualizer; set => SetProperty(ref _voiceVisualizer, value); }
        public bool LipSyncEnabled { get => _lipSync; set => SetProperty(ref _lipSync, value); }

        /// <summary>AudioLevelMic as a percent, 0-200 (100 = unchanged).</summary>
        public double MicVolume { get => _micVolume; set => SetProperty(ref _micVolume, value); }
        public IReadOnlyList<string> VoiceInputDevices { get; }
        public IReadOnlyList<string> VoiceOutputDevices { get; }
        public int VoiceInputIndex { get => _voiceInputIndex; set => SetProperty(ref _voiceInputIndex, value); }
        public int VoiceOutputIndex { get => _voiceOutputIndex; set => SetProperty(ref _voiceOutputIndex, value); }

        /// <summary>The live view model, for the mic level meter next to the gain slider.</summary>
        public MainViewModel Owner => _owner;

        private static (IReadOnlyList<string> Names, string[] Ids, int Index) VoiceDeviceChoices(MainViewModel owner, bool input, string current)
        {
            var names = new List<string> { "Default system device" };
            var ids = new List<string> { "Default" };
            try
            {
                var endpoints = owner.ListVoiceEndpoints(input);
                foreach (var endpoint in endpoints)
                {
                    names.Add(endpoint.Name);
                    ids.Add(endpoint.Id);
                }
            }
            catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException or PlatformNotSupportedException)
            {
            }

            var index = ids.IndexOf(string.IsNullOrEmpty(current) ? "Default" : current);
            if (index < 0)
            {
                // A remembered device that is unplugged stays selected (the official list keeps it until changed).
                names.Add($"{current} (not connected)");
                ids.Add(current);
                index = ids.Count - 1;
            }

            return (names, ids.ToArray(), index);
        }

        /// <summary>MediaSoundsEarLocation: hear sounds from the camera (0) or the avatar (1).</summary>
        public int EarLocationIndex { get => _earLocationIndex; set => SetProperty(ref _earLocationIndex, value); }

        /// <summary>The Game control page (controller mappings, speed, roll, device options).</summary>
        public GameControlPreferencesViewModel GameControl { get; }

        public IReadOnlyList<string> EarLocationOptions { get; } = ["Camera position", "Avatar position"];

        private static double Percent(double level) => Math.Round(Math.Clamp(level, 0d, 1d) * 100d);

        private static double Level(double percent) => Math.Clamp(percent, 0d, 100d) / 100d;

        /// <summary>EnableLookAtTarget: broadcast where the avatar looks.</summary>
        public bool LookAtHints
        {
            get => _lookAtHints;
            set => SetProperty(ref _lookAtHints, value);
        }

        /// <summary>LimitLookAtTarget: object look-at targets are sent as a point within 2 m of the head.</summary>
        public bool LimitLookAtTarget
        {
            get => _limitLookAtTarget;
            set => SetProperty(ref _limitLookAtTarget, value);
        }

        /// <summary>EnableSelectionHints: broadcast the point-at arm when selecting or grabbing.</summary>
        public bool SelectionHints
        {
            get => _selectionHints;
            set => SetProperty(ref _selectionHints, value);
        }

        /// <summary>"Only friends and groups know I'm online": UserInfo directory visibility "hidden".</summary>
        public bool HideOnlineStatus
        {
            get => _hideOnlineStatus;
            set => SetProperty(ref _hideOnlineStatus, value);
        }

        public bool CanEditOnlineStatus
        {
            get => _canEditOnlineStatus;
            private set => SetProperty(ref _canEditOnlineStatus, value);
        }

        /// <summary>"Show my profile info in Search results": the profile's allow_publish.</summary>
        public bool ShowInSearch
        {
            get => _showInSearch;
            set => SetProperty(ref _showInSearch, value);
        }

        public bool CanEditShowInSearch
        {
            get => _canEditShowInSearch;
            private set => SetProperty(ref _canEditShowInSearch, value);
        }

        public string PrivacyStatus
        {
            get => _privacyStatus;
            private set => SetProperty(ref _privacyStatus, value);
        }

        /// <summary>
        /// Reads the account settings the page edits (LLFloaterPreference::setPersonalInfo): directory visibility
        /// "default" or "hidden" enables the online checkbox; any other value shows it checked and read-only.
        /// </summary>
        public async Task LoadPrivacyAsync()
        {
            var privacy = await _owner.ReadAccountPrivacyAsync();
            if (privacy is null)
            {
                PrivacyStatus = "Log in to change these settings.";
                return;
            }

            if (privacy.Value.DirectoryVisibility is { } visibility)
            {
                _originalHideOnlineStatus = visibility != "default";
                HideOnlineStatus = _originalHideOnlineStatus;
                CanEditOnlineStatus = visibility is "default" or "hidden";
            }

            if (privacy.Value.AllowPublish is { } allowPublish)
            {
                _originalShowInSearch = allowPublish;
                ShowInSearch = allowPublish;
                CanEditShowInSearch = true;
            }

            PrivacyStatus = CanEditOnlineStatus || CanEditShowInSearch
                ? string.Empty
                : "The grid did not return your account settings.";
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

        /// <summary>DoNotDisturbModeResponse (panel_preferences_general.xml:435): the Do Not Disturb auto-reply.</summary>
        public string DoNotDisturbResponse
        {
            get => _doNotDisturbResponse;
            set => SetProperty(ref _doNotDisturbResponse, value);
        }

        /// <summary>False under RLV <c>@sendim</c>: the response is shown but cannot be changed.</summary>
        public bool CanEditDoNotDisturbResponse { get; }

        public bool SpeakSentMessages
        {
            get => _speakSentMessages;
            set => SetProperty(ref _speakSentMessages, value);
        }

        public bool Apply()
        {
            if (CommitColorRows() == false)
            {
                return false;
            }

            var settings = _owner.Settings;
            settings.Theme = (ViewerTheme)Math.Clamp(ThemeIndex, 0, 4);
            settings.LightColors = _lightColors.Clone();
            settings.DarkColors = _darkColors.Clone();
            settings.HighContrastColors = _highContrastColors.Clone();
            settings.CustomColors = _customColors.Clone();
            settings.NameFormat = (ViewerNameFormat)Math.Clamp(NameFormatIndex, 0, 2);
            settings.UiScale = ScaleValues[Math.Clamp(ScaleIndex, 0, ScaleValues.Length - 1)];
            settings.NeighborRegionLimit = NeighborRegionValues[NeighborRegionIndex];
            settings.NetworkBandwidthKbps = NetworkBandwidthValues[NetworkBandwidthIndex];
            settings.WorldQualityAuto = QualityAuto;
            var hudOnly = WorldRendererIndex == 1;
            settings.WorldShowNameTags = NameTagModeIndex != 0;
            settings.WorldBriefNameTags = NameTagModeIndex == 2;
            settings.WorldUseChatBubbles = UseChatBubbles;
            settings.WorldDoubleClickAction = DoubleClickActionIndex;
            settings.WorldAvatarImpostors = AvatarImpostors;
            settings.WorldAvatarMaxComplexity = AvatarComplexityValues[Math.Clamp(AvatarComplexityIndex, 0, AvatarComplexityValues.Length - 1)];
            settings.WorldAvatarColorizeJellyDolls = ColorizeJellyDolls;
            settings.WorldAvatarComplexityMode = (WorldAvatarComplexityMode)Math.Clamp(AvatarComplexityModeIndex, 0, 2);
            settings.WorldVolumeLodBias = VolumeLodValues[VolumeLodIndex];
            settings.WorldTonemap = Tonemap;
            settings.WorldCasSharpness = CasSharpnessValues[CasSharpnessIndex];
            settings.WorldAntiAliasing = AntiAliasingIndex;
            settings.WorldDepthOfField = DepthOfField;
            settings.WorldScreenSpaceReflections = ScreenSpaceReflections;
            settings.SwitchToSharedEnvironmentAfterTeleport = SwitchToSharedEnvironment;
            settings.AnnounceChat = AnnounceChat;
            settings.RlvEnabled = RlvEnabled;
            settings.RlvShowCommands = RlvShowCommands;
            settings.RlvAnswerInstantMessageQueries = RlvAnswerInstantMessageQueries;
            settings.RlvSplitRedirectedChat = RlvSplitRedirectedChat;
            settings.RlvRenameSharedItemsOnWear = RlvRenameSharedItemsOnWear;
            settings.RlvAllowOocChat = RlvAllowOocChat;
            settings.RlvShowEllipsis = RlvShowEllipsis;
            settings.RlvSharedWear = RlvSharedWear;
            settings.RlvForbidGiveToRlv = RlvForbidGiveToRlv;
            settings.RlvNoSetEnv = RlvNoSetEnv;
            settings.RlvTemporaryAttachments = RlvTemporaryAttachments;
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
            settings.ShowScriptErrors = ShowScriptErrors;
            settings.ScriptErrorsInWindow = ScriptErrorsInWindow;
            settings.SendTypingIndicators = SendTypingIndicators;
            settings.AutoReplace = AutoReplace;
            settings.ChatAutocompleteGestures = AutocompleteGestures;
            settings.LogChat = LogChat;
            settings.DoNotDisturbResponse = string.Equals(DoNotDisturbResponse?.Trim(), MainViewModel.DefaultDoNotDisturbResponse, StringComparison.Ordinal)
                ? string.Empty
                : DoNotDisturbResponse?.Trim() ?? string.Empty;
            settings.WorldLookAtHints = LookAtHints;
            settings.WorldLimitLookAtTarget = LimitLookAtTarget;
            settings.WorldSelectionHints = SelectionHints;
            // Account settings go to the grid only when they changed (LLFloaterPreference::saveSettings / apply).
            bool? hideOnline = CanEditOnlineStatus && HideOnlineStatus != _originalHideOnlineStatus ? HideOnlineStatus : null;
            bool? allowPublish = CanEditShowInSearch && ShowInSearch != _originalShowInSearch ? ShowInSearch : null;
            if (hideOnline is not null || allowPublish is not null)
            {
                _ = _owner.ApplyAccountPrivacyAsync(hideOnline, allowPublish);
            }
            settings.AudioLevelMaster = Level(MasterVolume);
            settings.AudioLevelUi = Level(UiVolume);
            settings.AudioLevelAmbient = Level(AmbientVolume);
            settings.AudioLevelSfx = Level(SfxVolume);
            settings.AudioLevelMusic = Level(MusicVolume);
            settings.AudioLevelMedia = Level(MediaVolume);
            settings.MuteAudio = MuteAudio;
            settings.MuteUi = MuteUi;
            settings.MuteAmbient = MuteAmbient;
            settings.MuteSounds = MuteSounds;
            settings.MuteMusic = MuteMusic;
            settings.MuteMedia = MuteMedia;
            settings.MuteWhenMinimized = MuteWhenMinimized;
            settings.EnableGestureSounds = EnableGestureSounds;
            settings.EnableCollisionSounds = EnableCollisionSounds;
            settings.PlaySoundNewConversation = PlaySoundNewConversation;
            settings.PlaySoundChatMention = PlaySoundChatMention;
            settings.ChatAlertTexts = [.. ChatAlertMatcher.Clean((ChatAlertText ?? string.Empty).Split('\n'))];
            settings.ChatAlertSoundEnabled = ChatAlertSoundEnabled;
            settings.ChatAlertSound = ChatAlertSounds[Math.Clamp(ChatAlertSoundIndex, 0, ChatAlertSounds.Length - 1)].Id;
            settings.ChatAlertHighlight = ChatAlertHighlight;
            settings.ConfirmWebLinks = ConfirmWebLinks;
            settings.MediaSoundsEarLocation = Math.Clamp(EarLocationIndex, 0, 1);
            settings.EnableVoiceChat = EnableVoiceChat;
            settings.AudioLevelVoice = Level(VoiceVolume);
            settings.MuteVoice = MuteVoice;
            settings.VoiceEarLocation = Math.Clamp(VoiceEarLocationIndex, 0, 2);
            settings.VoiceNoiseSuppressionLevel = Math.Clamp(NoiseSuppressionIndex, 0, 4);
            settings.PushToTalkToggle = PushToTalkToggle;
            settings.PttCurrentlyEnabled = PttEnabled;
            settings.VoiceAutomaticGainControl = VoiceAutomaticGainControl;
            settings.VoiceEchoCancellation = VoiceEchoCancellation;
            settings.VoiceVisualizerEnabled = VoiceVisualizerEnabled;
            settings.LipSyncEnabled = LipSyncEnabled;
            settings.AudioLevelMic = Math.Clamp(MicVolume, 0, 200) / 100d;
            settings.VoiceInputAudioDevice = _voiceInputIds[Math.Clamp(VoiceInputIndex, 0, _voiceInputIds.Length - 1)];
            settings.VoiceOutputAudioDevice = _voiceOutputIds[Math.Clamp(VoiceOutputIndex, 0, _voiceOutputIds.Length - 1)];
            // A new object, so the gamepad poll recompiles its bindings on the next sample.
            settings.GameControl = GameControl.ToSettings();
            var accountDefault = ViewerPaths.LogsDirectory(settings.PathAccountName);
            settings.ChatLogDirectory = string.Equals(ChatLogDirectory.Trim(), accountDefault, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : ChatLogDirectory;
            _owner.ApplyPreferences();
            // Saves the setting and starts or stops world asset loading.
            _owner.WorldHudOnly = hudOnly;
            return true;
        }

        private static int NearestBandwidthIndex(int bandwidthKbps)
        {
            var best = 4;
            for (var index = 1; index < NetworkBandwidthValues.Length; index++)
            {
                if (Math.Abs(NetworkBandwidthValues[index] - bandwidthKbps) < Math.Abs(NetworkBandwidthValues[best] - bandwidthKbps))
                {
                    best = index;
                }
            }

            return best;
        }

        private static int NearestCasSharpnessIndex(double sharpness)
        {
            var best = 0;
            for (var index = 1; index < CasSharpnessValues.Length; index++)
            {
                if (Math.Abs(CasSharpnessValues[index] - sharpness) < Math.Abs(CasSharpnessValues[best] - sharpness))
                {
                    best = index;
                }
            }

            return best;
        }

        private static int NearestVolumeLodIndex(double bias)
        {
            var best = 2;
            for (var index = 1; index < VolumeLodValues.Length; index++)
            {
                if (Math.Abs(VolumeLodValues[index] - bias) < Math.Abs(VolumeLodValues[best] - bias))
                {
                    best = index;
                }
            }

            return best;
        }

        private static int NearestAvatarComplexityIndex(uint limit)
        {
            var best = 0;
            for (var index = 1; index < AvatarComplexityValues.Length; index++)
            {
                if (Math.Abs((long)AvatarComplexityValues[index] - limit) < Math.Abs((long)AvatarComplexityValues[best] - limit))
                {
                    best = index;
                }
            }

            return best;
        }

        private static int InitialColorThemeIndex(ViewerSettings settings)
        {
            return settings.Theme switch
            {
                ViewerTheme.Light => 0,
                ViewerTheme.Dark => 1,
                ViewerTheme.HighContrast => 2,
                ViewerTheme.Custom => 3,
                _ => ViewerThemeManager.ActivePalette.IsDark == true ? 1 : 0,
            };
        }

        private ViewerColorPalette PaletteForColorIndex(int index)
        {
            return index switch
            {
                0 => _lightColors,
                1 => _darkColors,
                2 => _highContrastColors,
                _ => _customColors,
            };
        }

        private static ViewerColorPalette DefaultPaletteForColorIndex(int index)
        {
            return index switch
            {
                0 => ViewerColorPalette.CreateLight(),
                1 => ViewerColorPalette.CreateDark(),
                2 => ViewerColorPalette.CreateHighContrast(),
                _ => ViewerColorPalette.CreateCustom(),
            };
        }

        private void LoadColorRows()
        {
            ChatTextColorRows.Clear();
            ChatSenderColorRows.Clear();
            ChatBackgroundColorRows.Clear();
            InterfaceColorRows.Clear();
            var defaults = DefaultPaletteForColorIndex(_colorThemeIndex);

            AddColorRow(ChatTextColorRows, "Message text",
                "Body text for nearby chat, instant messages, groups, and conferences.",
                _colorPalette.ChatMessageText, defaults.ChatMessageText, value => _colorPalette.ChatMessageText = value);
            AddColorRow(ChatTextColorRows, "Timestamp",
                "The bracketed time before each message.",
                _colorPalette.ChatTimestamp, defaults.ChatTimestamp, value => _colorPalette.ChatTimestamp = value);
            AddColorRow(ChatTextColorRows, "Context label",
                "The group, conference, or presence label before the sender.",
                _colorPalette.ChatContext, defaults.ChatContext, value => _colorPalette.ChatContext = value);
            AddColorRow(ChatTextColorRows, "History text",
                "Messages loaded from saved or session history.",
                _colorPalette.ChatHistoryText, defaults.ChatHistoryText, value => _colorPalette.ChatHistoryText = value);

            AddColorRow(ChatSenderColorRows, "Nearby sender",
                "Sender names for ordinary nearby chat.",
                _colorPalette.ChatSenderNearby, defaults.ChatSenderNearby, value => _colorPalette.ChatSenderNearby = value);
            AddColorRow(ChatSenderColorRows, "Whisper sender",
                "Sender names for whispered chat.",
                _colorPalette.ChatSenderWhisper, defaults.ChatSenderWhisper, value => _colorPalette.ChatSenderWhisper = value);
            AddColorRow(ChatSenderColorRows, "Shout sender",
                "Sender names for shouted chat.",
                _colorPalette.ChatSenderShout, defaults.ChatSenderShout, value => _colorPalette.ChatSenderShout = value);
            AddColorRow(ChatSenderColorRows, "Instant message sender",
                "Sender names for direct instant messages.",
                _colorPalette.ChatSenderDirect, defaults.ChatSenderDirect, value => _colorPalette.ChatSenderDirect = value);
            AddColorRow(ChatSenderColorRows, "Group sender",
                "Sender names in group chat.",
                _colorPalette.ChatSenderGroup, defaults.ChatSenderGroup, value => _colorPalette.ChatSenderGroup = value);
            AddColorRow(ChatSenderColorRows, "Conference sender",
                "Sender names in ad-hoc conferences.",
                _colorPalette.ChatSenderConference, defaults.ChatSenderConference, value => _colorPalette.ChatSenderConference = value);
            AddColorRow(ChatSenderColorRows, "System sender",
                "System labels such as region and viewer notices.",
                _colorPalette.ChatSenderSystem, defaults.ChatSenderSystem, value => _colorPalette.ChatSenderSystem = value);
            AddColorRow(ChatSenderColorRows, "Server sender",
                "Sender names for simulator server messages.",
                _colorPalette.ChatSenderServer, defaults.ChatSenderServer, value => _colorPalette.ChatSenderServer = value);
            AddColorRow(ChatSenderColorRows, "Notice sender",
                "Sender labels for object and script notices.",
                _colorPalette.ChatSenderNotice, defaults.ChatSenderNotice, value => _colorPalette.ChatSenderNotice = value);
            AddColorRow(ChatSenderColorRows, "Presence sender",
                "Names in residents entering and leaving the region.",
                _colorPalette.ChatSenderPresence, defaults.ChatSenderPresence, value => _colorPalette.ChatSenderPresence = value);
            AddColorRow(ChatSenderColorRows, "Error sender",
                "Error labels and object alerts.",
                _colorPalette.ChatSenderError, defaults.ChatSenderError, value => _colorPalette.ChatSenderError = value);
            AddColorRow(ChatSenderColorRows, "Object sender",
                "Sender names for scripted object chat.",
                _colorPalette.ChatSenderObject, defaults.ChatSenderObject, value => _colorPalette.ChatSenderObject = value);
            AddColorRow(ChatSenderColorRows, "Linden sender",
                "Linden Lab staff names in chat.",
                _colorPalette.ChatSenderLinden, defaults.ChatSenderLinden, value => _colorPalette.ChatSenderLinden = value);

            AddColorRow(ChatBackgroundColorRows, "Your message background",
                "Tint behind messages you send.",
                _colorPalette.ChatOwnBackground, defaults.ChatOwnBackground, value => _colorPalette.ChatOwnBackground = value);
            AddColorRow(ChatBackgroundColorRows, "System message background",
                "Tint behind system, server, and notice messages.",
                _colorPalette.ChatSystemBackground, defaults.ChatSystemBackground, value => _colorPalette.ChatSystemBackground = value);
            AddColorRow(ChatBackgroundColorRows, "Error message background",
                "Tint behind error messages.",
                _colorPalette.ChatErrorBackground, defaults.ChatErrorBackground, value => _colorPalette.ChatErrorBackground = value);
            AddColorRow(ChatSenderColorRows, "Link",
                "Links in chat (HTMLLinkColor).",
                _colorPalette.ChatLink, defaults.ChatLink, value => _colorPalette.ChatLink = value);
            AddColorRow(ChatSenderColorRows, "Link address detail",
                "The port, path and query after a web link's host.",
                _colorPalette.ChatLinkQuery, defaults.ChatLinkQuery, value => _colorPalette.ChatLinkQuery = value);
            AddColorRow(ChatSenderColorRows, "Mention",
                "Resident mentions in chat (ChatMentionFont).",
                _colorPalette.ChatMention, defaults.ChatMention, value => _colorPalette.ChatMention = value);
            AddColorRow(ChatBackgroundColorRows, "Mention background",
                "Highlight behind a mention of another resident.",
                _colorPalette.ChatMentionBackground, defaults.ChatMentionBackground, value => _colorPalette.ChatMentionBackground = value);
            AddColorRow(ChatBackgroundColorRows, "Self mention background",
                "Highlight behind a mention of you.",
                _colorPalette.ChatSelfMentionBackground, defaults.ChatSelfMentionBackground, value => _colorPalette.ChatSelfMentionBackground = value);
            AddColorRow(ChatBackgroundColorRows, "Text alert background",
                "Highlight behind your chat alert texts.",
                _colorPalette.ChatAlertBackground, defaults.ChatAlertBackground, value => _colorPalette.ChatAlertBackground = value);

            AddColorRow(InterfaceColorRows, "Window background",
                "The main viewer window and dialog background.",
                _colorPalette.WindowBackground, defaults.WindowBackground, value => _colorPalette.WindowBackground = value);
            AddColorRow(InterfaceColorRows, "Panel background",
                "Chat, nearby, inventory, and header panels.",
                _colorPalette.PanelBackground, defaults.PanelBackground, value => _colorPalette.PanelBackground = value);
            AddColorRow(InterfaceColorRows, "Panel border",
                "Borders around panels and toolbars.",
                _colorPalette.PanelBorder, defaults.PanelBorder, value => _colorPalette.PanelBorder = value);
            AddColorRow(InterfaceColorRows, "Card background",
                "Background inside section cards.",
                _colorPalette.CardBackground, defaults.CardBackground, value => _colorPalette.CardBackground = value);
            AddColorRow(InterfaceColorRows, "Card border",
                "Borders around section cards.",
                _colorPalette.CardBorder, defaults.CardBorder, value => _colorPalette.CardBorder = value);
            AddColorRow(InterfaceColorRows, "Text",
                "Default text throughout the viewer.",
                _colorPalette.Foreground, defaults.Foreground, value => _colorPalette.Foreground = value);
            AddColorRow(InterfaceColorRows, "Muted text",
                "Secondary text, captions, and timestamps.",
                _colorPalette.MutedForeground, defaults.MutedForeground, value => _colorPalette.MutedForeground = value);
            AddColorRow(InterfaceColorRows, "Accent",
                "Links, headings, focus, and selected controls.",
                _colorPalette.Accent, defaults.Accent, value => _colorPalette.Accent = value);
            AddColorRow(InterfaceColorRows, "Error text",
                "Error labels outside the chat transcript.",
                _colorPalette.ErrorForeground, defaults.ErrorForeground, value => _colorPalette.ErrorForeground = value);
            AddColorRow(InterfaceColorRows, "Warning text",
                "Warning labels outside the chat transcript.",
                _colorPalette.WarningForeground, defaults.WarningForeground, value => _colorPalette.WarningForeground = value);
            AddColorRow(InterfaceColorRows, "Success text",
                "Success labels outside the chat transcript.",
                _colorPalette.SuccessForeground, defaults.SuccessForeground, value => _colorPalette.SuccessForeground = value);
            AddColorRow(InterfaceColorRows, "Chat background",
                "The transcript and chat list background.",
                _colorPalette.ChatBackground, defaults.ChatBackground, value => _colorPalette.ChatBackground = value);
            AddColorRow(InterfaceColorRows, "Your chat background",
                "The highlighted row for your own conversation.",
                _colorPalette.ChatMineBackground, defaults.ChatMineBackground, value => _colorPalette.ChatMineBackground = value);
            AddColorRow(InterfaceColorRows, "Unread background",
                "The unread conversation and selection tint.",
                _colorPalette.UnreadBackground, defaults.UnreadBackground, value => _colorPalette.UnreadBackground = value);
            AddColorRow(InterfaceColorRows, "Selection background",
                "Selected list rows and text selection.",
                _colorPalette.SelectionBackground, defaults.SelectionBackground, value => _colorPalette.SelectionBackground = value);
            AddColorRow(InterfaceColorRows, "Focus border",
                "Keyboard focus outlines.",
                _colorPalette.FocusBorder, defaults.FocusBorder, value => _colorPalette.FocusBorder = value);
            AddColorRow(InterfaceColorRows, "Danger background",
                "Destructive or blocked-action surfaces.",
                _colorPalette.DangerBackground, defaults.DangerBackground, value => _colorPalette.DangerBackground = value);
            AddColorRow(InterfaceColorRows, "Control background",
                "Buttons, text boxes, combo boxes, and list surfaces.",
                _colorPalette.ControlBackground, defaults.ControlBackground, value => _colorPalette.ControlBackground = value);
            AddColorRow(InterfaceColorRows, "Control text",
                "Text inside buttons, text boxes, and combo boxes.",
                _colorPalette.ControlForeground, defaults.ControlForeground, value => _colorPalette.ControlForeground = value);
            AddColorRow(InterfaceColorRows, "Control border",
                "Borders around buttons and input controls.",
                _colorPalette.ControlBorder, defaults.ControlBorder, value => _colorPalette.ControlBorder = value);
            AddColorRow(InterfaceColorRows, "Control hover",
                "Button and input hover background.",
                _colorPalette.ControlHoverBackground, defaults.ControlHoverBackground, value => _colorPalette.ControlHoverBackground = value);
            AddColorRow(InterfaceColorRows, "Control pressed",
                "Button and input pressed background.",
                _colorPalette.ControlPressedBackground, defaults.ControlPressedBackground, value => _colorPalette.ControlPressedBackground = value);
            AddColorRow(InterfaceColorRows, "Menu background",
                "Drop-down menus and tooltips.",
                _colorPalette.MenuBackground, defaults.MenuBackground, value => _colorPalette.MenuBackground = value);
            AddColorRow(InterfaceColorRows, "Menu text",
                "Text in drop-down menus and tooltips.",
                _colorPalette.MenuForeground, defaults.MenuForeground, value => _colorPalette.MenuForeground = value);
        }

        private static void AddColorRow(
            ObservableCollection<ColorSettingViewModel> rows,
            string label,
            string helpText,
            string? value,
            string? defaultValue,
            Action<string> setter)
        {
            var fallback = defaultValue ?? "#000000";
            rows.Add(new ColorSettingViewModel(label, helpText, value ?? fallback, fallback, setter));
        }

        private bool CommitColorRows()
        {
            var valid = true;
            foreach (var row in AllColorRows())
            {
                if (row.Commit() == false)
                {
                    valid = false;
                }
            }

            ColorErrorText = valid == true ? string.Empty : "Fix the highlighted colors before saving.";
            return valid;
        }

        private IEnumerable<ColorSettingViewModel> AllColorRows()
        {
            return ChatTextColorRows
                .Concat(ChatSenderColorRows)
                .Concat(ChatBackgroundColorRows)
                .Concat(InterfaceColorRows);
        }

        private void ResetColorPalette()
        {
            var defaults = DefaultPaletteForColorIndex(_colorThemeIndex);
            switch (_colorThemeIndex)
            {
                case 0:
                    _lightColors = defaults;
                    break;
                case 1:
                    _darkColors = defaults;
                    break;
                case 2:
                    _highContrastColors = defaults;
                    break;
                default:
                    _customColors = defaults;
                    break;
            }

            _colorPalette = defaults;
            ColorErrorText = string.Empty;
            LoadColorRows();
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
