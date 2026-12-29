using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One kind of message, offer or call that can make a sound.</summary>
    public sealed class MessageSoundOption(string text, MessageSounds kind, bool isOn) : ObservableObject
    {
        private bool _isOn = isOn;

        public string Text { get; } = text;

        public MessageSounds Kind { get; } = kind;

        public bool IsOn { get => _isOn; set => SetProperty(ref _isOn, value); }
    }

    /// <summary>The Viewing page, the message sounds and the space on disk.</summary>
    public sealed partial class PreferencesViewModel
    {
        private static readonly int[] s_awaySeconds = [0, 120, 300, 600, 1800];
        private static readonly int[] s_signOutMinutes = [0, 15, 30, 60, 120, 240];
        private static readonly int[] s_scriptJumps = [0, 50, 100, 500, 1000];
        private const int QuietStep = 30;
        private static readonly int[] s_particleLimits = [0, 256, 1024, 2048, WorldParticleSimulator.UsualLimit, 8192];
        private static readonly int[] s_cacheMegabytes = [1024, 2048, 4096, DiskSpace.DefaultMegabytes, 16384, 32768];

        private static readonly int[] s_textDistances = [0, 8, 20, 50, 100];
        private static readonly int[] s_payConfirmations = [PayChoices.NeverConfirm, 0, 50, PayChoices.UsualConfirmation, 1000, 5000];

        private bool _sitWhenAway;
        private int _signOutIndex;
        private int _scriptJumpIndex;
        private bool _keepComputerAwake;
        private int _screenPrivacyIndex;
        private bool _quietHours;
        private int _quietFromIndex;
        private int _quietToIndex;
        private bool _themeByClock;
        private int _nightThemeIndex;
        private int _nightFromIndex;
        private int _nightToIndex;
        private bool _leaveBeforeRestart;
        private bool _returnAfterRestart;
        private bool _revokeAnimationsOnStand;
        private int _textDistanceIndex;
        private int _worldChatLineIndex;
        private int _payConfirmIndex;
        private bool _nameTagFriends;
        private bool _nameTagUsernames;
        private bool _nameTagSelf;
        private int _nameTagTitlesIndex;
        private double _mouselookSensitivity;
        private bool _mouselookInvert;
        private bool _mouselookShowBody;
        private bool _editCameraMovement;
        private bool _appearanceCameraMovement;
        private double _viewAngle;
        private double _cameraDistance;
        private double _hudSize;
        private bool _hidePlants;
        private int _particleLimitIndex;
        private bool _letterKeysStartChat;
        private bool _arrowKeysAlwaysMove;
        private bool _playTypingAnimation;
        private bool _playTalkAnimation;
        private bool _jumpTakesOff;
        private int _awayIndex;
        private int _diskSpaceIndex;
        private string _diskCacheText = "Not measured yet.";
        private bool _isClearingDiskCache;

        public IReadOnlyList<MessageSoundOption> MessageSoundOptions { get; private set; } = [];

        public bool NameTagFriends { get => _nameTagFriends; set => SetProperty(ref _nameTagFriends, value); }
        public bool NameTagUsernames { get => _nameTagUsernames; set => SetProperty(ref _nameTagUsernames, value); }
        public bool NameTagSelf { get => _nameTagSelf; set => SetProperty(ref _nameTagSelf, value); }
        public IReadOnlyList<string> NameTagTitleOptions { get; } = ["None", "Only my own", "Everyone's"];
        public int NameTagTitlesIndex { get => _nameTagTitlesIndex; set => SetProperty(ref _nameTagTitlesIndex, value); }

        /// <summary>Per cent of the usual speed.</summary>
        public double MouselookSensitivity
        {
            get => _mouselookSensitivity;
            set
            {
                if (SetProperty(ref _mouselookSensitivity, value))
                {
                    OnPropertyChanged(nameof(MouselookSensitivityText));
                }
            }
        }

        public string MouselookSensitivityText => $"{MouselookSensitivity:0}%";
        public bool MouselookInvert { get => _mouselookInvert; set => SetProperty(ref _mouselookInvert, value); }
        public bool MouselookShowBody { get => _mouselookShowBody; set => SetProperty(ref _mouselookShowBody, value); }

        public double ViewAngle
        {
            get => _viewAngle;
            set
            {
                if (SetProperty(ref _viewAngle, value))
                {
                    OnPropertyChanged(nameof(ViewAngleText));
                }
            }
        }

        public string ViewAngleText => $"{ViewAngle:0}°";

        /// <summary>Per cent of the usual distance.</summary>
        public double CameraDistance
        {
            get => _cameraDistance;
            set
            {
                if (SetProperty(ref _cameraDistance, value))
                {
                    OnPropertyChanged(nameof(CameraDistanceText));
                }
            }
        }

        public string CameraDistanceText => $"{CameraDistance:0}%";

        /// <summary>Per cent of the real size.</summary>
        public double HudSize
        {
            get => _hudSize;
            set
            {
                if (SetProperty(ref _hudSize, value))
                {
                    OnPropertyChanged(nameof(HudSizeText));
                }
            }
        }

        public string HudSizeText => $"{HudSize:0}%";

        public IReadOnlyList<string> ParticleLimitOptions { get; } =
            [.. s_particleLimits.Select(static limit => limit switch
            {
                0 => "None",
                WorldParticleSimulator.UsualLimit => $"Up to {limit} (usual)",
                _ => $"Up to {limit}",
            })];

        public bool EditCameraMovement { get => _editCameraMovement; set => SetProperty(ref _editCameraMovement, value); }
        public bool AppearanceCameraMovement { get => _appearanceCameraMovement; set => SetProperty(ref _appearanceCameraMovement, value); }
        public bool HidePlants { get => _hidePlants; set => SetProperty(ref _hidePlants, value); }

        public int ParticleLimitIndex { get => _particleLimitIndex; set => SetProperty(ref _particleLimitIndex, value); }
        public bool LetterKeysStartChat { get => _letterKeysStartChat; set => SetProperty(ref _letterKeysStartChat, value); }
        public bool ArrowKeysAlwaysMove { get => _arrowKeysAlwaysMove; set => SetProperty(ref _arrowKeysAlwaysMove, value); }
        public bool PlayTypingAnimation { get => _playTypingAnimation; set => SetProperty(ref _playTypingAnimation, value); }
        public bool PlayTalkAnimation { get => _playTalkAnimation; set => SetProperty(ref _playTalkAnimation, value); }
        public bool JumpTakesOff { get => _jumpTakesOff; set => SetProperty(ref _jumpTakesOff, value); }
        public IReadOnlyList<string> AwayOptions { get; } = [.. s_awaySeconds.Select(static seconds => seconds == 0 ? "Never" : $"After {seconds / 60} minutes")];
        public IReadOnlyList<string> SignOutOptions { get; } = [.. s_signOutMinutes.Select(static minutes => minutes switch
        {
            0 => "Never",
            < 60 => $"After {minutes} minutes",
            60 => "After an hour",
            _ => $"After {minutes / 60} hours",
        })];
        public int SignOutIndex { get => _signOutIndex; set => SetProperty(ref _signOutIndex, value); }
        public IReadOnlyList<string> ScriptJumpOptions { get; } = [.. s_scriptJumps.Select(static jump => jump == 0 ? "Never" : $"By {jump} or more")];
        public int ScriptJumpIndex { get => _scriptJumpIndex; set => SetProperty(ref _scriptJumpIndex, value); }
        public bool KeepComputerAwake { get => _keepComputerAwake; set => SetProperty(ref _keepComputerAwake, value); }
        public IReadOnlyList<string> ScreenPrivacyOptions { get; } = ["None of them", "All but the main window", "All of them"];
        public int ScreenPrivacyIndex { get => _screenPrivacyIndex; set => SetProperty(ref _screenPrivacyIndex, value); }
        public bool CanKeepComputerAwake { get; } = OperatingSystem.IsWindows();
        public bool QuietHours { get => _quietHours; set => SetProperty(ref _quietHours, value); }
        public bool ThemeByClock { get => _themeByClock; set => SetProperty(ref _themeByClock, value); }
        public int NightThemeIndex { get => _nightThemeIndex; set => SetProperty(ref _nightThemeIndex, value); }
        public int NightFromIndex { get => _nightFromIndex; set => SetProperty(ref _nightFromIndex, value); }
        public int NightToIndex { get => _nightToIndex; set => SetProperty(ref _nightToIndex, value); }
        public IReadOnlyList<string> QuietTimeOptions { get; private set; } = [];
        public int QuietFromIndex { get => _quietFromIndex; set => SetProperty(ref _quietFromIndex, value); }
        public int QuietToIndex { get => _quietToIndex; set => SetProperty(ref _quietToIndex, value); }
        public bool SitWhenAway { get => _sitWhenAway; set => SetProperty(ref _sitWhenAway, value); }
        public bool LeaveBeforeRestart { get => _leaveBeforeRestart; set => SetProperty(ref _leaveBeforeRestart, value); }
        public bool ReturnAfterRestart { get => _returnAfterRestart; set => SetProperty(ref _returnAfterRestart, value); }
        public bool RevokeAnimationsOnStand { get => _revokeAnimationsOnStand; set => SetProperty(ref _revokeAnimationsOnStand, value); }

        public IReadOnlyList<string> WorldChatLineOptions { get; } = ["Nothing", "Nearby chat", "Nearby chat and instant messages", "All chats, groups too"];
        public int WorldChatLineIndex { get => _worldChatLineIndex; set => SetProperty(ref _worldChatLineIndex, value); }

        public IReadOnlyList<string> TextDistanceOptions { get; } =
            [.. s_textDistances.Select(static distance => distance switch { 0 => "Never", 8 => "Up to 8 m away (usual)", _ => $"Up to {distance} m away" })];
        public int TextDistanceIndex { get => _textDistanceIndex; set => SetProperty(ref _textDistanceIndex, value); }

        public IReadOnlyList<string> PayConfirmOptions { get; } =
            [.. s_payConfirmations.Select(static above => above switch
            {
                PayChoices.NeverConfirm => "Never",
                0 => "Always",
                PayChoices.UsualConfirmation => $"Over L${above} (usual)",
                _ => $"Over L${above}",
            })];
        public int PayConfirmIndex { get => _payConfirmIndex; set => SetProperty(ref _payConfirmIndex, value); }

        public int AwayIndex { get => _awayIndex; set => SetProperty(ref _awayIndex, value); }
        public IReadOnlyList<string> DiskSpaceOptions { get; } = [.. s_cacheMegabytes.Select(static size => size == DiskSpace.DefaultMegabytes ? $"{size / 1024} GB (usual)" : $"{size / 1024} GB")];
        public int DiskSpaceIndex { get => _diskSpaceIndex; set => SetProperty(ref _diskSpaceIndex, value); }

        public string DiskCacheText { get => _diskCacheText; private set => SetProperty(ref _diskCacheText, value); }
        public bool CanClearDiskCache { get => !_isClearingDiskCache; private set => SetProperty(ref _isClearingDiskCache, !value); }

        public async Task MeasureDiskCacheAsync()
        {
            DiskCacheText = "Measuring…";
            var (downloads, decoded) = await _owner.MeasureDiskCachesAsync();
            DiskCacheText = $"In use: {Size(downloads + decoded)}.";
        }

        public async Task ClearDiskCacheAsync()
        {
            CanClearDiskCache = false;
            DiskCacheText = "Deleting…";
            var freed = await _owner.ClearDiskCachesAsync();
            DiskCacheText = $"{Size(freed)} freed.";
            CanClearDiskCache = true;
        }

        internal static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes / (double)(1 << 20):0} MB";

        private static int NearestIndex(int[] values, int value) =>
            Array.IndexOf(values, values.MinBy(candidate => Math.Abs((long)candidate - value)));

        private void LoadViewing(ViewerSettings settings)
        {
            _nameTagFriends = settings.NameTagFriends;
            _nameTagUsernames = settings.NameTagUsernames;
            _nameTagSelf = settings.NameTagSelf;
            _nameTagTitlesIndex = settings.NameTagTitles;
            _mouselookSensitivity = settings.MouselookSensitivity * 100;
            _mouselookInvert = settings.MouselookInvert;
            _mouselookShowBody = settings.MouselookShowBody;
            _editCameraMovement = settings.EditCameraMovement;
            _appearanceCameraMovement = settings.AppearanceCameraMovement;
            _viewAngle = settings.ViewAngle;
            _cameraDistance = Math.Clamp(settings.CameraDistanceScale, 0.5, 3) * 100;
            _hudSize = settings.WorldHudSize * 100;
            _hidePlants = settings.WorldHidePlants;
            _particleLimitIndex = NearestIndex(s_particleLimits, settings.WorldParticleLimit);
            _letterKeysStartChat = settings.LetterKeysStartChat;
            _arrowKeysAlwaysMove = settings.ArrowKeysAlwaysMove;
            _playTypingAnimation = settings.PlayTypingAnimation;
            _playTalkAnimation = settings.PlayTalkAnimation;
            _jumpTakesOff = settings.JumpTakesOff;
            _awayIndex = settings.AwaySeconds == 0 ? 0 : Math.Max(1, NearestIndex(s_awaySeconds, settings.AwaySeconds));
            _sitWhenAway = settings.SitWhenAway;
            _signOutIndex = settings.SignOutAfterAwayMinutes == 0 ? 0 : Math.Max(1, NearestIndex(s_signOutMinutes, settings.SignOutAfterAwayMinutes));
            _scriptJumpIndex = settings.ScriptCountJump == 0 ? 0 : Math.Max(1, NearestIndex(s_scriptJumps, settings.ScriptCountJump));
            _keepComputerAwake = settings.KeepComputerAwake;
            _screenPrivacyIndex = Math.Clamp((int)settings.ScreenPrivacy, 0, 2);
            _quietHours = settings.QuietHours;
            _quietFromIndex = settings.QuietFromMinutes / QuietStep;
            _quietToIndex = settings.QuietToMinutes / QuietStep;
            _themeByClock = settings.ThemeByClock;
            _nightThemeIndex = (int)settings.NightTheme;
            _nightFromIndex = settings.NightFromMinutes / QuietStep;
            _nightToIndex = settings.NightToMinutes / QuietStep;
            var clock = settings.Use24HourClock ? "HH:mm" : "h:mm tt";
            QuietTimeOptions = [.. Enumerable.Range(0, 24 * 60 / QuietStep).Select(step => TimeOnly.MinValue.AddMinutes(step * QuietStep).ToString(clock, System.Globalization.CultureInfo.CurrentCulture))];
            _leaveBeforeRestart = settings.LeaveBeforeRestart;
            _returnAfterRestart = settings.ReturnAfterRestart;
            _revokeAnimationsOnStand = settings.RevokeAnimationsOnStand;
            _worldChatLineIndex = (int)settings.WorldChatLines;
            _textDistanceIndex = NearestIndex(s_textDistances, settings.FloatingTextDistance);
            _payConfirmIndex = NearestIndex(s_payConfirmations, settings.PayConfirmAbove);
            _diskSpaceIndex = NearestIndex(s_cacheMegabytes, settings.DiskCacheMegabytes);
            MessageSoundOption Option(string text, MessageSounds kind) => new(text, kind, (settings.MessageSounds & kind) != 0);
            MessageSoundOptions =
            [
                Option("Messages from friends", MessageSounds.FriendMessage),
                Option("Messages from other people", MessageSounds.OtherMessage),
                Option("Group chat", MessageSounds.GroupChat),
                Option("Conference chat", MessageSounds.Conference),
                Option("Nearby chat", MessageSounds.NearbyChat),
                Option("Chat from objects", MessageSounds.ObjectChat),
                Option("Items offered to me", MessageSounds.ItemOffer),
                Option("Teleport offers", MessageSounds.TeleportOffer),
                Option("Voice calls", MessageSounds.VoiceCall),
            ];
        }

        private void ApplyViewing(ViewerSettings settings)
        {
            settings.NameTagFriends = NameTagFriends;
            settings.NameTagUsernames = NameTagUsernames;
            settings.NameTagSelf = NameTagSelf;
            settings.NameTagTitles = Math.Clamp(NameTagTitlesIndex, 0, 2);
            settings.MouselookSensitivity = Math.Clamp(MouselookSensitivity / 100, 0.1, 5);
            settings.MouselookInvert = MouselookInvert;
            settings.MouselookShowBody = MouselookShowBody;
            settings.EditCameraMovement = EditCameraMovement;
            settings.AppearanceCameraMovement = AppearanceCameraMovement;
            settings.ViewAngle = Math.Clamp(ViewAngle, 10, 170);
            settings.CameraDistanceScale = Math.Clamp(CameraDistance / 100, 0.5, 3);
            settings.WorldHudSize = Math.Clamp(HudSize / 100, 0.5, 2);
            settings.WorldHidePlants = HidePlants;
            settings.WorldParticleLimit = s_particleLimits[Math.Clamp(ParticleLimitIndex, 0, s_particleLimits.Length - 1)];
            settings.LetterKeysStartChat = LetterKeysStartChat;
            settings.ArrowKeysAlwaysMove = ArrowKeysAlwaysMove;
            settings.PlayTypingAnimation = PlayTypingAnimation;
            settings.PlayTalkAnimation = PlayTalkAnimation;
            settings.JumpTakesOff = JumpTakesOff;
            settings.AwaySeconds = s_awaySeconds[Math.Clamp(AwayIndex, 0, s_awaySeconds.Length - 1)];
            settings.SitWhenAway = SitWhenAway;
            settings.SignOutAfterAwayMinutes = s_signOutMinutes[Math.Clamp(SignOutIndex, 0, s_signOutMinutes.Length - 1)];
            settings.ScriptCountJump = s_scriptJumps[Math.Clamp(ScriptJumpIndex, 0, s_scriptJumps.Length - 1)];
            settings.KeepComputerAwake = KeepComputerAwake;
            settings.ScreenPrivacy = (ScreenPrivacyMode)Math.Clamp(ScreenPrivacyIndex, 0, 2);
            settings.QuietHours = QuietHours;
            settings.QuietFromMinutes = Math.Clamp(QuietFromIndex, 0, (24 * 60 / QuietStep) - 1) * QuietStep;
            settings.QuietToMinutes = Math.Clamp(QuietToIndex, 0, (24 * 60 / QuietStep) - 1) * QuietStep;
            settings.ThemeByClock = ThemeByClock;
            settings.NightTheme = (ViewerTheme)Math.Clamp(NightThemeIndex, 0, 4);
            settings.NightFromMinutes = Math.Clamp(NightFromIndex, 0, (24 * 60 / QuietStep) - 1) * QuietStep;
            settings.NightToMinutes = Math.Clamp(NightToIndex, 0, (24 * 60 / QuietStep) - 1) * QuietStep;
            settings.LeaveBeforeRestart = LeaveBeforeRestart;
            settings.ReturnAfterRestart = ReturnAfterRestart;
            settings.RevokeAnimationsOnStand = RevokeAnimationsOnStand;
            settings.WorldChatLines = (WorldChatLineChoice)Math.Clamp(WorldChatLineIndex, 0, (int)WorldChatLineChoice.Everything);
            settings.FloatingTextDistance = s_textDistances[Math.Clamp(TextDistanceIndex, 0, s_textDistances.Length - 1)];
            settings.PayConfirmAbove = s_payConfirmations[Math.Clamp(PayConfirmIndex, 0, s_payConfirmations.Length - 1)];
            settings.DiskCacheMegabytes = s_cacheMegabytes[Math.Clamp(DiskSpaceIndex, 0, s_cacheMegabytes.Length - 1)];
            settings.MessageSounds = MessageSoundOptions.Where(static option => option.IsOn).Aggregate(MessageSounds.None, static (sum, option) => sum | option.Kind);
        }
    }
}
