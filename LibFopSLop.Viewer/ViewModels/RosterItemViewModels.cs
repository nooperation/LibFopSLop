using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A friend as shown in the People tab.</summary>
    public sealed class FriendViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _name;
        private string _username = string.Empty;
        private string _displayName = string.Empty;
        private bool _online;
        private uint _rightsTo;
        private uint _rightsFrom;
        private string _locationText = string.Empty;
        private bool _isTracked;
        private Bitmap? _avatarImage;
        private bool _avatarLoading;
        private int _rightsUpdateVersion;
        private uint? _pendingRightsTo;
        private DateTimeOffset _pendingRightsUntil;

        public FriendViewModel(MainViewModel owner, Guid agentId, string name, bool online, uint rightsTo, uint rightsFrom)
        {
            _owner = owner;
            AgentId = agentId;
            _name = name;
            _online = online;
            _rightsTo = rightsTo;
            _rightsFrom = rightsFrom;
            InstantMessageCommand = new RelayCommand(() => _owner.OpenDirectMessage(AgentId, FormattedName, isKnown: true), () => _owner.RlvAllowsConversation(AgentId));
            ProfileCommand = new RelayCommand(() => _owner.RequestResidentProfile(AgentId, Name, isKnown: true));
            TrackCommand = new AsyncRelayCommand(() => _owner.TrackFriendAsync(this));
            TerminateCommand = new AsyncRelayCommand(() => _owner.TerminateFriendshipAsync(this));
        }

        public Guid AgentId { get; }

        public string Name
        {
            get => _name;
            private set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(FormattedName));
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(AccessibleName));
                    OnPropertyChanged(nameof(AvatarImageAlt));
                    OnPropertyChanged(nameof(Initial));
                }
            }
        }

        public bool Online
        {
            get => _online;
            private set
            {
                if (SetProperty(ref _online, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(StatusText));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string FormattedName => _owner.FormatResidentName(AgentId, Name, _username, _displayName);
        public string UnlabelledName => _owner.FormatResidentName(Name, _username, _displayName);
        public string DisplayName => Online ? FormattedName : $"{FormattedName} (offline)";
        public string StatusText => Online ? "Online" : _owner.LastSeenText(AgentId) is { Length: > 0 } seen ? $"Offline, seen online {seen}" : "Offline";
        public string Initial => string.IsNullOrWhiteSpace(FormattedName) ? "?" : FormattedName.Trim()[..1].ToUpperInvariant();

        public Bitmap? AvatarImage
        {
            get => _avatarImage;
            private set
            {
                if (SetProperty(ref _avatarImage, value))
                {
                    OnPropertyChanged(nameof(HasAvatarImage));
                }
            }
        }

        public bool HasAvatarImage => AvatarImage is not null;
        public string AvatarImageAlt => $"Profile picture of {FormattedName}";

        public async Task EnsureAvatarImageAsync(SecondLifeClient client, CancellationToken token)
        {
            if (AvatarImage is not null || _avatarLoading)
            {
                return;
            }

            _avatarLoading = true;
            try
            {
                var profile = await client.Avatar.GetAgentProfileAsync(AgentId, token).ConfigureAwait(true);
                if (profile.SlImageId != Guid.Empty)
                {
                    AvatarImage = await _owner.Textures.GetTextureAsync(client, profile.SlImageId, token, TextureImageService.RowDimension).ConfigureAwait(true);
                }
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                // The initial remains in place when a profile picture is unavailable.
            }
            finally
            {
                _avatarLoading = false;
            }
        }

        /// <summary>The time the friend was seen became known.</summary>
        public void RefreshStatus()
        {
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public uint RightsTo
        {
            get => _rightsTo;
            private set
            {
                if (SetProperty(ref _rightsTo, value))
                {
                    OnPropertyChanged(nameof(RightsText));
                    OnPropertyChanged(nameof(AccessibleName));
                    OnPropertyChanged(nameof(CanSeeOnline));
                    OnPropertyChanged(nameof(CanSeeMap));
                    OnPropertyChanged(nameof(CanChangeMap));
                    OnPropertyChanged(nameof(CanModifyObjects));
                }
            }
        }

        public uint RightsFrom
        {
            get => _rightsFrom;
            private set => SetProperty(ref _rightsFrom, value);
        }

        public bool CanSeeOnline
        {
            get => (RightsTo & 1) != 0;
            set
            {
                if (value != CanSeeOnline)
                {
                    _ = ChangeRightsAsync(FriendRights.Change(RightsTo, FriendRights.SeeOnline, value));
                }
            }
        }

        public bool CanSeeMap
        {
            get => (RightsTo & 2) != 0;
            set
            {
                if (value != CanSeeMap)
                {
                    _ = ChangeRightsAsync(FriendRights.Change(RightsTo, FriendRights.SeeOnMap, value));
                }
            }
        }

        /// <summary>The place on the map goes only to friends who may see that the user is online.</summary>
        public bool CanChangeMap => CanSeeOnline || CanSeeMap;

        public bool CanModifyObjects
        {
            get => _isAskingToEdit || (RightsTo & FriendRights.EditObjects) != 0;
            set
            {
                if (value != CanModifyObjects)
                {
                    _ = ChangeEditRightAsync(value);
                }
            }
        }

        private bool _isAskingToEdit;

        /// <summary>Asks before giving the right that can cost everything the user has built (LLFloaterProfilePermissions::confirmModifyRights).</summary>
        private async Task ChangeEditRightAsync(bool grant)
        {
            if (grant)
            {
                // The tick counts as set meanwhile: a box only takes back a value that has changed
                _isAskingToEdit = true;
                OnPropertyChanged(nameof(CanModifyObjects));
                var isSure = false;
                try
                {
                    isSure = _owner.ConfirmAsync is { } confirm
                        && await confirm("Edit your objects?", FriendRights.EditQuestion(FormattedName)).ConfigureAwait(true);
                }
                finally
                {
                    _isAskingToEdit = false;
                    OnPropertyChanged(nameof(CanModifyObjects));
                }

                if (isSure == false)
                {
                    return;
                }
            }

            await ChangeRightsAsync(FriendRights.Change(RightsTo, FriendRights.EditObjects, grant)).ConfigureAwait(true);
        }

        private async Task ChangeRightsAsync(uint mask)
        {
            var previous = RightsTo;
            var version = Interlocked.Increment(ref _rightsUpdateVersion);
            RightsTo = mask;
            MarkRightsPending(mask);
            var saved = false;
            try
            {
                saved = await _owner.GrantFriendRightsAsync(this, mask).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                // The session ended while the update was in flight; fall back below.
            }

            if (saved == false && version == Volatile.Read(ref _rightsUpdateVersion))
            {
                CancelPendingRights();
                RightsTo = previous;
            }
        }

        public string RightsText
        {
            get
            {
                var parts = new List<string>();
                if ((RightsTo & 1) != 0)
                {
                    parts.Add("sees your online status");
                }

                if ((RightsTo & 2) != 0)
                {
                    parts.Add("sees your map location");
                }

                if ((RightsTo & 4) != 0)
                {
                    parts.Add("may modify your objects");
                }
                return parts.Count == 0 ? "No granted rights" : string.Join(", ", parts);
            }
        }

        public string LocationText
        {
            get => _locationText;
            private set => SetProperty(ref _locationText, value);
        }

        public bool IsTracked
        {
            get => _isTracked;
            private set => SetProperty(ref _isTracked, value);
        }

        public string AccessibleName => $"{FormattedName}, {StatusText}, {RightsText}{(LocationText.Length > 0 ? $", {LocationText}" : string.Empty)}";

        public RelayCommand InstantMessageCommand { get; }
        public RelayCommand ProfileCommand { get; }
        public AsyncRelayCommand TrackCommand { get; }
        public AsyncRelayCommand TerminateCommand { get; }

        public void UpdateName(string name)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                Name = name;
            }
        }

        public void UpdateDisplayName(string? username, string? displayName)
        {
            _username = username ?? string.Empty;
            _displayName = displayName ?? string.Empty;
            OnPropertyChanged(nameof(FormattedName));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(AccessibleName));
            OnPropertyChanged(nameof(AvatarImageAlt));
            OnPropertyChanged(nameof(Initial));
        }

        /// <summary>The colour of the user's own label or of a list this friend is on.</summary>
        public IBrush? LabelBrush => _owner.LabelBrushFor(AgentId);
        public bool HasLabelBrush => LabelBrush is not null;

        public void RefreshNameFormat()
        {
            OnPropertyChanged(nameof(FormattedName));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(LabelBrush));
            OnPropertyChanged(nameof(HasLabelBrush));
            OnPropertyChanged(nameof(AccessibleName));
            OnPropertyChanged(nameof(AvatarImageAlt));
            OnPropertyChanged(nameof(Initial));
        }

        public void UpdatePresence(bool online)
        {
            Online = online;
        }

        /// <summary>Applies a server roster snapshot, ignoring a stale value while a local change settles.</summary>
        public void UpdateRights(uint rightsTo, uint rightsFrom)
        {
            if (_pendingRightsTo is { } pending)
            {
                if (rightsTo == pending)
                {
                    _pendingRightsTo = null;
                }
                else if (TrueTime.UtcNow < _pendingRightsUntil)
                {
                    RightsFrom = rightsFrom;
                    return;
                }
                else
                {
                    _pendingRightsTo = null;
                }
            }

            RightsTo = rightsTo;
            RightsFrom = rightsFrom;
        }

        private void MarkRightsPending(uint rightsTo)
        {
            _pendingRightsTo = rightsTo;
            _pendingRightsUntil = TrueTime.UtcNow + TimeSpan.FromSeconds(5);
        }

        private void CancelPendingRights()
        {
            _pendingRightsTo = null;
        }

        public System.Numerics.Vector2? GlobalLocation { get; private set; }

        /// <summary>Before asking anew: where they were an hour ago says nothing.</summary>
        internal void ForgetLocation() => GlobalLocation = null;

        public void UpdateLocation(string text, bool tracked, double? globalX = null, double? globalY = null)
        {
            LocationText = text;
            IsTracked = tracked;
            // Zero stands for not known (LLFloaterWorldMap::centerOnTarget, llfloaterworldmap.cpp:1517)
            if (globalX is { } x && globalY is { } y && (x != 0 || y != 0) && double.IsFinite(x) == true && double.IsFinite(y) == true)
            {
                GlobalLocation = new System.Numerics.Vector2((float)x, (float)y);
            }
        }
    }

    /// <summary>A group membership as shown in the profile Groups section and group lists.</summary>
    public sealed class GroupViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _name;
        private ulong _powers;
        private int _contribution;
        private bool _acceptNotices;
        private bool _isActive;
        private Guid _insigniaId;
        private Bitmap? _insignia;
        private bool _isInsigniaLoading;

        public GroupViewModel(
            MainViewModel owner,
            Guid groupId,
            string name,
            ulong powers,
            int contribution,
            bool acceptNotices,
            bool isActive,
            Guid insigniaId = default)
        {
            _owner = owner;
            GroupId = groupId;
            _name = name;
            _powers = powers;
            _contribution = contribution;
            _acceptNotices = acceptNotices;
            _isActive = isActive;
            _insigniaId = insigniaId;
            OpenChatCommand = new AsyncRelayCommand(() => _owner.OpenGroupChatAsync(this));
            InfoCommand = new RelayCommand(() => _owner.RequestGroupInfo(GroupId, Name));
            NoticesCommand = new RelayCommand(() => _owner.RequestGroupNotices(GroupId, Name));
            ActivateCommand = new AsyncRelayCommand(() => _owner.ActivateGroupAsync(this), () => !IsActive);
            LeaveCommand = new AsyncRelayCommand(() => _owner.LeaveGroupAsync(this));
            _ = LoadInsigniaAsync();
        }

        public Guid GroupId { get; }

        public string Name
        {
            get => _name;
            private set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public bool IsActive
        {
            get => _isActive;
            set
            {
                if (SetProperty(ref _isActive, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(AccessibleName));
                    ActivateCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public ulong Powers
        {
            get => _powers;
            private set => SetProperty(ref _powers, value);
        }

        public int Contribution
        {
            get => _contribution;
            private set => SetProperty(ref _contribution, value);
        }

        public bool AcceptNotices
        {
            get => _acceptNotices;
            private set
            {
                if (SetProperty(ref _acceptNotices, value))
                {
                    RefreshStatus();
                }
            }
        }

        /// <summary>What is switched off for the group; empty for one with everything on.</summary>
        public string StatusText => (AcceptNotices, _owner.IsGroupQuiet(GroupId)) switch
        {
            (true, true) => "Chat quiet",
            (false, false) => "No notices",
            (false, true) => "No notices, chat quiet",
            _ => string.Empty,
        };

        public void RefreshStatus()
        {
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public Guid InsigniaId
        {
            get => _insigniaId;
            private set => SetProperty(ref _insigniaId, value);
        }

        public Bitmap? Insignia
        {
            get => _insignia;
            private set
            {
                if (SetProperty(ref _insignia, value))
                {
                    OnPropertyChanged(nameof(HasInsignia));
                }
            }
        }

        public bool HasInsignia => Insignia is not null;
        public string InsigniaAlt => $"Group picture of {Name}";
        public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();
        public string CopySlurlText => $"secondlife:///app/group/{GroupId:D}/about";

        public string DisplayName => Name;
        public string AccessibleName => (IsActive ? $"{Name}, active group" : $"{Name}, not active") + (StatusText.Length > 0 ? $", {StatusText.ToLowerInvariant()}" : string.Empty);

        public AsyncRelayCommand OpenChatCommand { get; }
        public RelayCommand InfoCommand { get; }
        public RelayCommand NoticesCommand { get; }
        public AsyncRelayCommand ActivateCommand { get; }
        public AsyncRelayCommand LeaveCommand { get; }

        public void UpdateMembership(string name, ulong powers, int contribution, bool acceptNotices, Guid insigniaId = default)
        {
            Name = name;
            Powers = powers;
            Contribution = contribution;
            AcceptNotices = acceptNotices;
            if (insigniaId != Guid.Empty && insigniaId != InsigniaId)
            {
                InsigniaId = insigniaId;
                Insignia = null;
                _ = LoadInsigniaAsync();
            }
        }

        private async Task LoadInsigniaAsync()
        {
            if (InsigniaId == Guid.Empty || _isInsigniaLoading || _owner.Client is not { } client)
            {
                return;
            }

            _isInsigniaLoading = true;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                Insignia = await _owner.Textures.GetTextureAsync(client, InsigniaId, timeout.Token, TextureImageService.RowDimension).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A group picture is decorative; the name and actions remain available.
            }
            finally
            {
                _isInsigniaLoading = false;
            }
        }
    }

    /// <summary>An avatar observed in the region.</summary>
    public sealed class RadarAvatarViewModel : ObservableObject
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

        private readonly MainViewModel _owner;
        private string _name;
        private string _username = string.Empty;
        private string _displayName = string.Empty;
        private string _positionText = string.Empty;
        private System.Numerics.Vector3? _position;
        private ulong _regionHandle;
        private string _regionName = string.Empty;
        private double? _distance;
        private bool _isFriend;
        private Bitmap? _avatarImage;
        private bool _avatarLoading;
        private bool _avatarImageAttempted;

        public RadarAvatarViewModel(MainViewModel owner, Guid agentId, string name)
        {
            _owner = owner;
            AgentId = agentId;
            _name = name;
            InstantMessageCommand = new RelayCommand(() => _owner.OpenDirectMessage(AgentId, FormattedName), () => _owner.RlvAllowsConversation(AgentId));
            ProfileCommand = new RelayCommand(() => _owner.RequestResidentProfile(AgentId, Name));
            OfferTeleportCommand = new AsyncRelayCommand(() => _owner.OfferTeleportToAsync(AgentId, Name));
            PayCommand = new RelayCommand(() => _owner.RequestPayAsync(AgentId, Name));
        }

        public Guid AgentId { get; }

        /// <summary>When this list first showed them (LLRecentPeople arrival time).</summary>
        public DateTimeOffset FirstSeen { get; } = TrueTime.UtcNow;

        /// <summary>The resident's legacy First Last name, possibly still empty while it resolves.</summary>
        public string LegacyName => _name;

        /// <summary>The account name ("first.last") once display-name data has resolved it.</summary>
        public string Username => _username;

        /// <summary>The chosen display name, or an empty string while it is unknown.</summary>
        public string RawDisplayName => _displayName;

        public string Name
        {
            get => _name;
            private set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(FormattedName));
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(AccessibleName));
                    OnPropertyChanged(nameof(Initial));
                    OnPropertyChanged(nameof(AvatarImageAlt));
                }
            }
        }

        public string FormattedName => Name.Length == 0
            ? "Resolving name…"
            : _owner.RlvNameFor(AgentId, _owner.FormatResidentName(AgentId, Name, _username, _displayName));
        public string DisplayName => FormattedName;
        public string UnlabelledName => _owner.FormatResidentName(Name, _username, _displayName);
        public IBrush? LabelBrush => _owner.LabelBrushFor(AgentId);
        public bool HasLabelBrush => LabelBrush is not null;
        public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : _owner.RlvNameFor(AgentId, Name).Trim()[..1].ToUpperInvariant();
        public IBrush InitialBrush => InitialBrushes[(AgentId.GetHashCode() & 0x7FFFFFFF) % InitialBrushes.Length];

        /// <summary>The profile picture; none while <c>@shownames</c> hides who this is.</summary>
        public Bitmap? AvatarImage
        {
            get => _owner.RlvHidesName(AgentId) ? null : _avatarImage;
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
        public string AvatarImageAlt => $"Profile picture of {FormattedName}";

        public async Task EnsureAvatarImageAsync(SecondLifeClient client, CancellationToken token)
        {
            if (_avatarImage is not null || _avatarLoading || _avatarImageAttempted)
            {
                return;
            }

            _avatarLoading = true;
            _avatarImageAttempted = true;
            try
            {
                var profile = await client.Avatar.GetAgentProfileAsync(AgentId, token).ConfigureAwait(true);
                _owner.NoteAccountDate(profile);
                if (profile.SlImageId != Guid.Empty)
                {
                    AvatarImage = await _owner.Textures.GetTextureAsync(client, profile.SlImageId, token, TextureImageService.RowDimension).ConfigureAwait(true);
                }
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                // The initial remains in place when a profile picture is unavailable.
            }
            finally
            {
                _avatarLoading = false;
            }
        }

        public string PositionText
        {
            get => _positionText;
            private set
            {
                if (SetProperty(ref _positionText, value))
                {
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public System.Numerics.Vector3? Position
        {
            get => _position;
            private set => SetProperty(ref _position, value);
        }

        public ulong RegionHandle
        {
            get => _regionHandle;
            private set => SetProperty(ref _regionHandle, value);
        }

        /// <summary>The neighbouring region name, or an empty string when the avatar is in the current region.</summary>
        public string RegionName
        {
            get => _regionName.Length == 0 ? _regionName : _owner.RlvLocationText(_regionName);
            private set
            {
                if (SetProperty(ref _regionName, value))
                {
                    OnPropertyChanged(nameof(HasRegion));
                    OnPropertyChanged(nameof(DistanceAndRegionText));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public bool HasRegion => RegionName.Length > 0;

        public double? Distance
        {
            get => _distance;
            private set
            {
                var previous = _distance;
                // The raw distance changes on every movement; the text only shows whole metres, so
                // the derived strings are re-announced only when that rounded value changes.
                if (SetProperty(ref _distance, value)
                    && RosterDisplayText.SameWholeMetres(previous, value) == false)
                {
                    OnPropertyChanged(nameof(DistanceText));
                    OnPropertyChanged(nameof(DistanceAndRegionText));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string DistanceText => Distance is { } distance ? $"{distance:0} m" : string.Empty;

        public string DistanceAndRegionText
        {
            get
            {
                return string.Join(" · ", new[] { DistanceText, RegionName, _owner.AccountAgeText(AgentId) }.Where(static part => part.Length > 0));
            }
        }

        public void RefreshAccountAge()
        {
            OnPropertyChanged(nameof(DistanceAndRegionText));
            OnPropertyChanged(nameof(AccessibleName));
        }

        /// <summary>Whether the resident is a friend, as far as the user may know who it is.</summary>
        public bool IsFriend
        {
            get => _isFriend && _owner.RlvHidesName(AgentId) == false;
            set
            {
                if (SetProperty(ref _isFriend, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(Initial));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string AccessibleName
        {
            get
            {
                var name = Name.Length == 0 ? "unknown avatar" : FormattedName;
                var friend = IsFriend ? ", friend" : string.Empty;
                var distance = Distance is { } d ? $", {d:0} meters away" : string.Empty;
                var region = RegionName.Length == 0 ? string.Empty : $", in {RegionName}";
                var age = _owner.AccountAgeText(AgentId);
                return $"{name}{friend}{distance}{region}{(age.Length == 0 ? age : $", account {age} old")}{VoiceAccessibleText}";
            }
        }

        private static readonly IBrush VoiceIdleBrush = new ImmutableSolidColorBrush(Color.Parse("#7F8C99"));
        private static readonly IBrush VoiceSpeakingBrush = new ImmutableSolidColorBrush(Color.Parse("#2FBF5B"));
        private static readonly IBrush VoiceMutedBrush = new ImmutableSolidColorBrush(Color.Parse("#C0392B"));
        private bool _inVoice;
        private bool _isSpeaking;
        private bool _isVoiceMuted;
        private double _voiceLevel;

        /// <summary>
        /// Voice state for the Nearby list's speaker indicator (LLOutputMonitorCtrl): in the channel, speaking with its
        /// level, or muted by us. Set by the voice session poll; only changes raise notifications.
        /// </summary>
        public void SetVoiceState(bool inVoice, bool speaking, double level, bool muted)
        {
            level = inVoice && speaking ? Math.Round(Math.Clamp(level, 0, 1), 1) : 0;
            var changed = _inVoice != inVoice || _isSpeaking != speaking || _isVoiceMuted != muted;
            _inVoice = inVoice;
            _isSpeaking = speaking && inVoice;
            _isVoiceMuted = muted;
            if (_voiceLevel != level)
            {
                _voiceLevel = level;
                OnPropertyChanged(nameof(VoiceIndicatorOpacity));
            }

            if (changed)
            {
                OnPropertyChanged(nameof(InVoice));
                OnPropertyChanged(nameof(IsSpeaking));
                OnPropertyChanged(nameof(IsVoiceMuted));
                OnPropertyChanged(nameof(VoiceIndicatorBrush));
                OnPropertyChanged(nameof(VoiceIndicatorOpacity));
                OnPropertyChanged(nameof(VoiceIndicatorTip));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }

        public bool InVoice => _inVoice;
        public bool IsSpeaking => _isSpeaking;
        public bool IsVoiceMuted => _isVoiceMuted;
        public IBrush VoiceIndicatorBrush => _isVoiceMuted ? VoiceMutedBrush : _isSpeaking ? VoiceSpeakingBrush : VoiceIdleBrush;
        public double VoiceIndicatorOpacity => _isSpeaking ? 0.55 + (0.45 * Math.Min(1, _voiceLevel * 2)) : 0.8;
        public string VoiceIndicatorTip => _isVoiceMuted ? "In voice, muted by you" : _isSpeaking ? "Speaking" : "In voice";
        private string VoiceAccessibleText => !_inVoice ? string.Empty : _isVoiceMuted ? ", in voice, muted" : _isSpeaking ? ", speaking" : ", in voice";

        public RelayCommand InstantMessageCommand { get; }
        public RelayCommand ProfileCommand { get; }
        public AsyncRelayCommand OfferTeleportCommand { get; }
        public RelayCommand PayCommand { get; }

        public void UpdateDisplayName(string? username, string? displayName)
        {
            _username = username ?? string.Empty;
            _displayName = displayName ?? string.Empty;
            OnPropertyChanged(nameof(FormattedName));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public void RefreshRegionName()
        {
            OnPropertyChanged(nameof(RegionName));
            OnPropertyChanged(nameof(DistanceAndRegionText));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public void RefreshNameFormat()
        {
            OnPropertyChanged(nameof(FormattedName));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(AccessibleName));
            OnPropertyChanged(nameof(LabelBrush));
            OnPropertyChanged(nameof(HasLabelBrush));
            OnPropertyChanged(nameof(Initial));
            OnPropertyChanged(nameof(IsFriend));
            OnPropertyChanged(nameof(AvatarImage));
            OnPropertyChanged(nameof(HasAvatarImage));
            OnPropertyChanged(nameof(HasNoAvatarImage));
            OnPropertyChanged(nameof(AvatarImageAlt));
        }

        public void Update(
            string name,
            string positionText,
            double? distance,
            bool isFriend,
            System.Numerics.Vector3? position = null,
            ulong regionHandle = 0,
            string? regionName = null)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                Name = name;
            }

            if (regionHandle != 0)
            {
                RegionHandle = regionHandle;
            }

            if (regionName is not null)
            {
                RegionName = regionName;
            }

            PositionText = positionText;
            if (position is not null || regionHandle != 0)
            {
                // Name-only updates omit both; keep the last observed position and map dot.
                Position = position;
            }

            Distance = distance;
            IsFriend = isFriend;
        }
    }

    /// <summary>A non-avatar object observed in the region.</summary>
    public sealed class RadarObjectViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _name;
        private string _description;
        private string _positionText = string.Empty;
        private double? _distance;
        private Guid _ownerId;
        private string _ownerName = string.Empty;
        private bool _isGroupOwned;
        private bool _isScripted;
        private bool _isClickable;
        private bool _isSittable;
        private bool _isWornByMe;
        private bool _isWornByOther;
        private bool _isOwnedByMe;
        private bool _takesMoney;

        public RadarObjectViewModel(MainViewModel owner, Guid objectId, uint localId, string name, string description)
        {
            _owner = owner;
            ObjectId = objectId;
            LocalId = localId;
            _name = name;
            _description = description;
            TouchCommand = new AsyncRelayCommand(() => _owner.TouchObjectAsync(this));
            SitCommand = new AsyncRelayCommand(() => _owner.SitOnObjectAsync(this));
            PayCommand = new RelayCommand(() => _owner.RequestPayAsync(ObjectId, Name, isObject: true));
            TakeCommand = new AsyncRelayCommand(() => _owner.TakeObjectAsync(this));
            PropertiesCommand = new RelayCommand(() => _owner.RequestObjectProperties(ObjectId, DisplayName));
            EditCommand = new RelayCommand(() => _owner.RequestObjectEdit(ObjectId, DisplayName));
            OwnerProfileCommand = new RelayCommand(
                () =>
                {
                    if (OwnerId != Guid.Empty)
                    {
                        _owner.RequestResidentProfile(OwnerId, OwnerName);
                    }
                },
                () => OwnerId != Guid.Empty);
        }

        public Guid ObjectId { get; }
        public uint LocalId { get; }

        public string Name
        {
            get => _name;
            private set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string Description
        {
            get => _description;
            private set
            {
                if (SetProperty(ref _description, value))
                {
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string DisplayName => Name.Length == 0 ? $"Unnamed object #{LocalId}" : Name;

        public string PositionText
        {
            get => _positionText;
            private set => SetProperty(ref _positionText, value);
        }

        public double? Distance
        {
            get => _distance;
            private set
            {
                var previous = _distance;
                if (SetProperty(ref _distance, value)
                    && RosterDisplayText.SameWholeMetres(previous, value) == false)
                {
                    OnPropertyChanged(nameof(DistanceText));
                    OnPropertyChanged(nameof(DistanceDetail));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string DistanceText => Distance is { } distance ? $"{distance:0} m" : string.Empty;
        public string DistanceDetail => Distance is { } distance ? $"{distance:0} meters away" : "distance unknown";

        public Guid OwnerId
        {
            get => _ownerId;
            private set
            {
                if (SetProperty(ref _ownerId, value))
                {
                    OnPropertyChanged(nameof(HasOwner));
                    OnPropertyChanged(nameof(OwnerText));
                    OnPropertyChanged(nameof(OwnerLinkText));
                    OnPropertyChanged(nameof(AccessibleName));
                    OwnerProfileCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string OwnerName
        {
            get => _isGroupOwned || _ownerName.Length == 0 ? _ownerName : _owner?.RlvNameFor(OwnerId, _ownerName) ?? _ownerName;
            private set
            {
                if (SetProperty(ref _ownerName, value))
                {
                    OnPropertyChanged(nameof(OwnerText));
                    OnPropertyChanged(nameof(OwnerLinkText));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public bool HasOwner => OwnerId != Guid.Empty;

        public string OwnerText
        {
            get
            {
                if (_isGroupOwned)
                {
                    return "Owner: group-owned";
                }

                if (OwnerId == Guid.Empty)
                {
                    return "Owner unknown";
                }

                return OwnerName.Length == 0 ? "Owner: resolving…" : $"Owner: {OwnerName}";
            }
        }

        /// <summary>The owner name alone, used as a clickable profile link in compact rows.</summary>
        public string OwnerLinkText
        {
            get
            {
                if (_isGroupOwned)
                {
                    return "group-owned";
                }

                if (OwnerId == Guid.Empty)
                {
                    return "owner unknown";
                }

                return OwnerName.Length == 0 ? "resolving owner…" : OwnerName;
            }
        }

        // These flags change only through UpdateMetadata, which raises their notifications and the
        // derived TagsText/AccessibleName once per batch, and only when a value actually changed.
        public bool IsScripted => _isScripted;

        public bool IsClickable => _isClickable;

        public bool IsSittable => _isSittable;

        public bool IsWornByMe => _isWornByMe;

        public bool IsWornByOther => _isWornByOther;

        public bool IsOwnedByMe => _isOwnedByMe;

        public bool TakesMoney => _takesMoney;

        public string TagsText
        {
            get
            {
                var tags = new List<string>();
                if (IsScripted)
                {
                    tags.Add("scripted");
                }

                if (IsClickable)
                {
                    tags.Add("clickable");
                }

                if (IsSittable)
                {
                    tags.Add("sittable");
                }

                if (IsWornByMe)
                {
                    tags.Add("worn by you");
                }
                else if (IsWornByOther)
                {
                    tags.Add("worn by another resident");
                }

                if (IsOwnedByMe)
                {
                    tags.Add("owned by you");
                }

                if (_isGroupOwned)
                {
                    tags.Add("group-owned");
                }

                if (TakesMoney)
                {
                    tags.Add("takes money");
                }

                return tags.Count == 0 ? "No interaction tags" : string.Join(" · ", tags);
            }
        }

        public string AccessibleName
        {
            get
            {
                var description = Description.Length == 0 ? string.Empty : $", {Description}";
                var distance = Distance is { } d ? $", {d:0} meters away" : string.Empty;
                return $"{DisplayName}{description}{distance}, {OwnerText}, {TagsText}";
            }
        }

        public AsyncRelayCommand TouchCommand { get; }
        public AsyncRelayCommand SitCommand { get; }
        public RelayCommand PayCommand { get; }
        public AsyncRelayCommand TakeCommand { get; }
        public RelayCommand PropertiesCommand { get; }
        public RelayCommand EditCommand { get; }
        public RelayCommand OwnerProfileCommand { get; }

        public void Update(string name, string description, string positionText, double? distance, string ownerText)
        {
            Name = name;
            Description = description;
            PositionText = positionText;
            Distance = distance;
        }

        public void UpdateMetadata(
            Guid ownerId,
            string ownerName,
            bool isGroupOwned,
            bool isScripted,
            bool isClickable,
            bool isSittable,
            bool isWornByMe,
            bool isWornByOther,
            bool isOwnedByMe,
            bool takesMoney)
        {
            // The radar calls this for up to 300 rows every two seconds. OwnerText, TagsText and
            // AccessibleName build strings, so they are raised once and only when an input changed.
            var ownerChanged = false;
            var tagsChanged = false;
            if (_isGroupOwned != isGroupOwned)
            {
                _isGroupOwned = isGroupOwned;
                ownerChanged = true;
                tagsChanged = true;
            }

            if (_ownerId != ownerId)
            {
                _ownerId = ownerId;
                OnPropertyChanged(nameof(OwnerId));
                OnPropertyChanged(nameof(HasOwner));
                OwnerProfileCommand.RaiseCanExecuteChanged();
                ownerChanged = true;
            }

            if (SetProperty(ref _ownerName, ownerName, nameof(OwnerName)) == true)
            {
                ownerChanged = true;
            }

            tagsChanged |= SetProperty(ref _isScripted, isScripted, nameof(IsScripted));
            tagsChanged |= SetProperty(ref _isClickable, isClickable, nameof(IsClickable));
            tagsChanged |= SetProperty(ref _isSittable, isSittable, nameof(IsSittable));
            tagsChanged |= SetProperty(ref _isWornByMe, isWornByMe, nameof(IsWornByMe));
            tagsChanged |= SetProperty(ref _isWornByOther, isWornByOther, nameof(IsWornByOther));
            tagsChanged |= SetProperty(ref _isOwnedByMe, isOwnedByMe, nameof(IsOwnedByMe));
            tagsChanged |= SetProperty(ref _takesMoney, takesMoney, nameof(TakesMoney));
            if (ownerChanged == true)
            {
                OnPropertyChanged(nameof(OwnerText));
                OnPropertyChanged(nameof(OwnerLinkText));
            }

            if (tagsChanged == true)
            {
                OnPropertyChanged(nameof(TagsText));
            }

            if (ownerChanged == true || tagsChanged == true)
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }

        public void RefreshOwnerName()
        {
            OnPropertyChanged(nameof(OwnerName));
            OnPropertyChanged(nameof(OwnerText));
            OnPropertyChanged(nameof(OwnerLinkText));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public void UpdateOwnerName(string ownerName)
        {
            OwnerName = ownerName;
        }

        public void UpdateFamily(string name, string description, Guid ownerId)
        {
            if (string.IsNullOrWhiteSpace(name) == false)
            {
                Name = name;
            }

            if (string.IsNullOrWhiteSpace(description) == false)
            {
                Description = description;
            }

            if (ownerId != Guid.Empty)
            {
                OwnerId = ownerId;
            }
        }
    }

    /// <summary>Shared display-precision helpers for the radar rows.</summary>
    internal static class RosterDisplayText
    {
        /// <summary>
        /// True when two distances render the same whole-metre text (the rows format them with
        /// <c>{distance:0}</c>), so a resident or object moving a few centimetres does not rebuild and
        /// re-announce the row's accessible name. Formats with the same culture and pattern as the rows.
        /// </summary>
        internal static bool SameWholeMetres(double? left, double? right)
        {
            if (left is null || right is null)
            {
                return left is null && right is null;
            }

            var leftValue = left.Value;
            var rightValue = right.Value;
            if (leftValue == rightValue)
            {
                return true;
            }

            Span<char> leftText = stackalloc char[32];
            Span<char> rightText = stackalloc char[32];
            if (leftValue.TryFormat(leftText, out var leftLength, "0") == false
                || rightValue.TryFormat(rightText, out var rightLength, "0") == false)
            {
                // Too long to compare cheaply (an enormous value); treat it as a change.
                return false;
            }

            return leftText[..leftLength].SequenceEqual(rightText[..rightLength]);
        }
    }
}
