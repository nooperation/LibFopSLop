using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Numerics;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed class ProfileGroupItemViewModel
    {
        public ProfileGroupItemViewModel(Guid groupId, string name, Guid insigniaId)
        {
            GroupId = groupId;
            Name = name;
            InsigniaId = insigniaId;
        }

        public Guid GroupId { get; }
        public string Name { get; }
        public Guid InsigniaId { get; }
        public string AccessibleName => $"{Name}, group";
    }

    public sealed class ProfilePickItemViewModel : ObservableObject
    {
        private string _name;

        public ProfilePickItemViewModel(Guid pickId, string name)
        {
            PickId = pickId;
            _name = name;
        }

        public Guid PickId { get; }
        public string Name => _name;
        public string AccessibleName => $"Pick {Name}";

        public void ApplyName(string name)
        {
            if (SetProperty(ref _name, name))
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public sealed record PickEditResult(string Name, string Description, Guid SnapshotId);

    /// <summary>Loads and edits one resident profile, including groups, pictures, and picks.</summary>
    public sealed class ProfileViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _legacyName;
        private string _username = string.Empty;
        private string _profileDisplayName = string.Empty;
        private string _about = string.Empty;
        private string _firstLifeAbout = string.Empty;
        private string _notes = string.Empty;
        private static readonly IBrush OnlineBrushValue = new ImmutableSolidColorBrush(Color.Parse("#45E07E"));
        private static readonly IBrush OfflineBrushValue = new ImmutableSolidColorBrush(Color.Parse("#E55353"));
        private static readonly IBrush UnknownBrushValue = new ImmutableSolidColorBrush(Color.Parse("#9AA7B4"));
        private string _memberSince = "Unknown";
        private DateTimeOffset? _memberSinceDate;
        private string _online = string.Empty;
        private string _customerType = string.Empty;
        private Guid _partnerId;
        private string _partnerName = string.Empty;
        private bool _isFriend;
        private string _status = "Loading profile…";
        private string _errorMessage = string.Empty;
        private bool _isLoading;
        private bool _canEdit;
        private bool _hideAge;
        private bool _allowPublish;
        private bool _canEditHideAge = true;
        private bool _canEditAllowPublish = true;
        private Bitmap? _avatarImage;
        private Bitmap? _firstLifeImage;
        private string _imageStatus = string.Empty;
        private Guid _avatarImageId;
        private Guid _firstLifeImageId;

        private ProfileGroupItemViewModel? _selectedGroup;
        private Bitmap? _selectedGroupImage;
        private Guid _selectedGroupImageId;
        private string _groupCharter = string.Empty;
        private string _groupStats = string.Empty;
        private string _groupMembership = string.Empty;
        private string _groupEnrollment = string.Empty;
        private string _groupStatus = string.Empty;
        private string _groupImageStatus = string.Empty;
        private bool _selectedGroupIsMember;
        private bool _selectedGroupOpenEnrollment;
        private int _selectedGroupFee;
        private CancellationTokenSource? _groupLoadCancellation;

        private ProfilePickItemViewModel? _selectedPick;
        private AvatarPick? _selectedPickData;
        private Bitmap? _pickSnapshot;
        private string _pickDescription = string.Empty;
        private string _pickLocation = string.Empty;
        private string _pickStatus = string.Empty;
        private CancellationTokenSource? _pickLoadCancellation;

        public ProfileViewModel(MainViewModel owner, Guid agentId, string name)
        {
            _owner = owner;
            AgentId = agentId;
            _legacyName = name;
            IsSelf = agentId == owner.SelfId;
            LoadCommand = new AsyncRelayCommand(LoadAsync, () => !IsLoading, ReportError);
            SaveAboutCommand = new AsyncRelayCommand(SaveAboutAsync, () => CanEditAbout, ReportError);
            SaveFirstLifeCommand = new AsyncRelayCommand(SaveFirstLifeAsync, () => IsSelf, ReportError);
            SaveNotesCommand = new AsyncRelayCommand(SaveNotesAsync, () => CanEditNotes, ReportError);
            SavePrivacyCommand = new AsyncRelayCommand(SavePrivacyAsync, () => IsSelf && !IsLoading, ReportError);
            UploadAvatarImageCommand = new AsyncRelayCommand(
                () => UploadImageAsync(ProfileImageKind.SecondLife),
                () => IsSelf && IsLoading == false,
                ReportError);
            RemoveAvatarImageCommand = new AsyncRelayCommand(
                () => RemoveImageAsync(ProfileImageKind.SecondLife),
                () => IsSelf && IsLoading == false,
                ReportError);
            UploadFirstLifeImageCommand = new AsyncRelayCommand(
                () => UploadImageAsync(ProfileImageKind.FirstLife),
                () => IsSelf && IsLoading == false,
                ReportError);
            RemoveFirstLifeImageCommand = new AsyncRelayCommand(
                () => RemoveImageAsync(ProfileImageKind.FirstLife),
                () => IsSelf && IsLoading == false,
                ReportError);

            OpenGroupInfoCommand = new RelayCommand(OpenSelectedGroupInfo, () => SelectedGroup is not null);
            GroupChatCommand = new AsyncRelayCommand(GroupChatAsync, () => SelectedGroup is not null, ReportError);
            ActivateGroupCommand = new AsyncRelayCommand(ActivateGroupAsync, () => _selectedGroupIsMember, ReportError);
            LeaveGroupCommand = new AsyncRelayCommand(LeaveGroupAsync, () => _selectedGroupIsMember, ReportError);
            JoinGroupCommand = new AsyncRelayCommand(JoinGroupAsync, () => _selectedGroupIsMember == false && _selectedGroupOpenEnrollment, ReportError);
            RefreshGroupCommand = new AsyncRelayCommand(LoadSelectedGroupAsync, () => SelectedGroup is not null, ReportError);

            TeleportToPickCommand = new AsyncRelayCommand(
                TeleportToPickAsync,
                () => _selectedPickData is { SimName.Length: > 0 },
                ReportError);
            Classifieds = new ProfileClassifiedsViewModel(owner, agentId, IsSelf);
            NewPickCommand = new AsyncRelayCommand(NewPickAsync, () => IsSelf && IsLoading == false, ReportError);
            EditPickCommand = new AsyncRelayCommand(EditSelectedPickAsync, () => IsSelf && _selectedPickData is not null, ReportError);
            MovePickHereCommand = new AsyncRelayCommand(MovePickHereAsync, () => IsSelf && _selectedPickData is not null, ReportError);
            DeletePickCommand = new AsyncRelayCommand(DeletePickAsync, () => IsSelf && _selectedPickData is not null, ReportError);

            FindOnMapCommand = new RelayCommand(
                () => _ = _owner.FindResidentOnMapAsync(AgentId, DisplayName),
                () => CanFindOnMap);
            PayCommand = new RelayCommand(() => _owner.RequestPayAsync(AgentId, DisplayName), () => IsOtherResident);
            InstantMessageCommand = new RelayCommand(() => _owner.OpenDirectMessage(AgentId, DisplayName, isKnown: true), () => IsOtherResident && _owner.RlvAllowsConversation(AgentId));
            BlockCommand = new RelayCommand(
                () => _ = _owner.BlockResidentAsync(AgentId, DisplayName),
                () => IsOtherResident);

            _owner.NameFormatChanged += OnNameFormatChanged;
            _owner.PropertyChanged += OnOwnerPropertyChanged;
            _owner.Friends.CollectionChanged += OnFriendsCollectionChanged;
        }

        public Guid AgentId { get; }
        public bool IsSelf { get; }
        public bool IsOtherResident => IsSelf == false;
        public string AgentIdText => AgentId.ToString("D");

        public bool IsFriend
        {
            get => _isFriend;
            private set
            {
                if (SetProperty(ref _isFriend, value))
                {
                    OnPropertyChanged(nameof(FriendActionLabel));
                    OnPropertyChanged(nameof(CanFindOnMap));
                    FindOnMapCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string FriendActionLabel => IsFriend ? "Remove friend" : "Add friend";

        public bool CanFindOnMap => IsSelf || (_owner.IsFriend(AgentId) && _owner.FriendSharesMap(AgentId));

        public string FindOnMapHelp => IsSelf
            ? "Centres the map on your current position."
            : "Available when this friend shares their map location with you.";

        public string AccountType => string.IsNullOrWhiteSpace(_customerType) ? "Unknown" : _customerType;

        public Guid PartnerId => _partnerId;
        public string PartnerName => _partnerName;
        public bool HasPartner => _partnerId != Guid.Empty;
        public bool HasNoPartner => HasPartner == false;
        public string PartnerText => HasPartner
            ? (string.IsNullOrWhiteSpace(_partnerName) ? "Resolving name…" : _partnerName)
            : "None";

        public string OnlineText => Online.Length == 0 ? "Status unknown" : Online;

        /// <summary>Second Life says "not online" of everybody who does not share it, so only of a friend who does is it true (LLPanelProfileSecondLife::updateOnlineStatus).</summary>
        internal static string OnlineStatusOf(bool? online, bool isShared) => online switch
        {
            true => "Online",
            false when isShared => "Offline",
            _ => string.Empty,
        };

        public IBrush OnlineBrush => Online switch
        {
            "Online" => OnlineBrushValue,
            "Offline" => OfflineBrushValue,
            _ => UnknownBrushValue,
        };

        public RelayCommand FindOnMapCommand { get; }
        public RelayCommand PayCommand { get; }
        public RelayCommand InstantMessageCommand { get; }
        public RelayCommand BlockCommand { get; }

        public Task OfferTeleportAsync(string? reason = null)
        {
            return _owner.OfferTeleportToAsync(AgentId, DisplayName, reason);
        }

        public Task OfferFriendAsync(string? reason = null)
        {
            return _owner.OfferFriendshipAsync(AgentId, DisplayName, reason);
        }

        public async Task RemoveFriendAsync()
        {
            await _owner.RemoveFriendAsync(AgentId, DisplayName).ConfigureAwait(true);
            IsFriend = _owner.IsFriend(AgentId);
        }

        public void Pay()
        {
            _owner.RequestPayAsync(AgentId, DisplayName);
        }

        public void SendInstantMessage()
        {
            _owner.OpenDirectMessage(AgentId, DisplayName, isKnown: true);
        }

        public Task BlockAsync()
        {
            return _owner.BlockResidentAsync(AgentId, DisplayName);
        }

        private void OnOwnerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // Raised with every change of the RLV restrictions
            if (e.PropertyName == nameof(MainViewModel.RlvActive))
            {
                InstantMessageCommand.RaiseCanExecuteChanged();
            }
        }

        private void UpdateFriendState()
        {
            IsFriend = _owner.IsFriend(AgentId);
            OnPropertyChanged(nameof(CanFindOnMap));
            FindOnMapCommand.RaiseCanExecuteChanged();
        }

        private void SetAccountType(string? value)
        {
            _customerType = value ?? string.Empty;
            OnPropertyChanged(nameof(AccountType));
        }

        private void SetPartner(Guid partnerId, string name)
        {
            _partnerId = partnerId;
            _partnerName = name;
            OnPropertyChanged(nameof(PartnerId));
            OnPropertyChanged(nameof(PartnerName));
            OnPropertyChanged(nameof(HasPartner));
            OnPropertyChanged(nameof(HasNoPartner));
            OnPropertyChanged(nameof(PartnerText));
        }

        public string DisplayName => _owner.FormatResidentName(_legacyName, _username, _profileDisplayName);
        public IReadOnlyList<string> LabelColorOptions { get; } = PersonLabel.Colors.Select(color => color.Name).ToArray();

        /// <summary>The user's own name for this resident; kept on this computer.</summary>
        public string LabelText
        {
            get => _owner.LabelFor(AgentId)?.Name ?? string.Empty;
            set => _owner.SetPersonLabel(AgentId, value ?? string.Empty, _owner.LabelFor(AgentId)?.Color ?? string.Empty);
        }

        public int LabelColorIndex
        {
            get => Math.Max(0, PersonLabel.Colors.ToList().FindIndex(color => color.Hex == (_owner.LabelFor(AgentId)?.Color ?? string.Empty)));
            set
            {
                if (value >= 0 && value < PersonLabel.Colors.Count && value != LabelColorIndex)
                {
                    _owner.SetPersonLabel(AgentId, LabelText, PersonLabel.Colors[value].Hex);
                }
            }
        }

        public string IdentityDetail => string.IsNullOrWhiteSpace(_username) ? string.Empty : _username;
        public bool HasIdentityDetail => IdentityDetail.Length > 0;
        public string WindowTitle => $"Profile — {DisplayName}";

        public string About
        {
            get => _about;
            set => SetProperty(ref _about, value);
        }

        public string FirstLifeAbout
        {
            get => _firstLifeAbout;
            set => SetProperty(ref _firstLifeAbout, value);
        }

        public string Notes
        {
            get => _notes;
            set => SetProperty(ref _notes, value);
        }

        public string MemberSince
        {
            get => _memberSince;
            private set => SetProperty(ref _memberSince, value);
        }

        public string Online
        {
            get => _online;
            private set
            {
                if (SetProperty(ref _online, value))
                {
                    OnPropertyChanged(nameof(OnlineText));
                    OnPropertyChanged(nameof(OnlineBrush));
                }
            }
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => ErrorMessage.Length > 0;

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetProperty(ref _isLoading, value))
                {
                    OnPropertyChanged(nameof(CanEditNotes));
                    OnPropertyChanged(nameof(IsNotesReadOnly));
                    LoadCommand.RaiseCanExecuteChanged();
                    SaveAboutCommand.RaiseCanExecuteChanged();
                    SaveFirstLifeCommand.RaiseCanExecuteChanged();
                    SaveNotesCommand.RaiseCanExecuteChanged();
                    SavePrivacyCommand.RaiseCanExecuteChanged();
                    UploadAvatarImageCommand.RaiseCanExecuteChanged();
                    RemoveAvatarImageCommand.RaiseCanExecuteChanged();
                    UploadFirstLifeImageCommand.RaiseCanExecuteChanged();
                    RemoveFirstLifeImageCommand.RaiseCanExecuteChanged();
                    NewPickCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool CanEditAbout
        {
            get => _canEdit;
            private set
            {
                if (SetProperty(ref _canEdit, value))
                {
                    OnPropertyChanged(nameof(IsAboutReadOnly));
                    SaveAboutCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool IsAboutReadOnly => !CanEditAbout;
        public bool IsFirstLifeReadOnly => !IsSelf;
        public bool CanEditNotes => !IsLoading;
        public bool IsNotesReadOnly => IsLoading;

        public bool HideAge
        {
            get => _hideAge;
            set => SetProperty(ref _hideAge, value);
        }

        public bool AllowPublish
        {
            get => _allowPublish;
            set => SetProperty(ref _allowPublish, value);
        }

        /// <summary>False when the current grid profile reply does not advertise hide_age.</summary>
        public bool CanEditHideAge
        {
            get => _canEditHideAge;
            private set
            {
                if (SetProperty(ref _canEditHideAge, value))
                {
                    OnPropertyChanged(nameof(HideAgeUnavailable));
                }
            }
        }

        public bool HideAgeUnavailable => IsSelf && CanEditHideAge == false;

        public bool CanEditAllowPublish
        {
            get => _canEditAllowPublish;
            private set => SetProperty(ref _canEditAllowPublish, value);
        }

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

        public Bitmap? FirstLifeImage
        {
            get => _firstLifeImage;
            private set
            {
                if (SetProperty(ref _firstLifeImage, value))
                {
                    OnPropertyChanged(nameof(HasFirstLifeImage));
                    OnPropertyChanged(nameof(HasNoFirstLifeImage));
                }
            }
        }

        public bool HasAvatarImage => AvatarImage is not null;
        public bool HasNoAvatarImage => AvatarImage is null;
        public bool HasFirstLifeImage => FirstLifeImage is not null;
        public bool HasNoFirstLifeImage => FirstLifeImage is null;
        public string AvatarImageAlt => $"Profile picture of {DisplayName}";
        public string FirstLifeImageAlt => $"First life picture of {DisplayName}";
        public Guid AvatarImageAssetId => _avatarImageId;
        public Guid FirstLifeImageAssetId => _firstLifeImageId;
        public Guid SelectedGroupImageAssetId => _selectedGroupImageId;
        public Guid PickSnapshotAssetId => _selectedPickData?.SnapshotId ?? Guid.Empty;

        public string ImageStatus
        {
            get => _imageStatus;
            private set => SetProperty(ref _imageStatus, value);
        }

        public ObservableCollection<ProfileGroupItemViewModel> ProfileGroups { get; } = [];
        public ObservableCollection<ProfilePickItemViewModel> ProfilePicks { get; } = [];

        public string GroupsSummary => ProfileGroups.Count == 0
            ? "No groups listed."
            : $"{ProfileGroups.Count} group{(ProfileGroups.Count == 1 ? string.Empty : "s")}.";
        public string PicksSummary => ProfilePicks.Count == 0
            ? "No picks listed."
            : $"{ProfilePicks.Count} pick{(ProfilePicks.Count == 1 ? string.Empty : "s")}.";

        public ProfileGroupItemViewModel? SelectedGroup
        {
            get => _selectedGroup;
            set
            {
                if (SetProperty(ref _selectedGroup, value))
                {
                    OnPropertyChanged(nameof(HasSelectedGroup));
                    OnPropertyChanged(nameof(SelectedGroupName));
                    OpenGroupInfoCommand.RaiseCanExecuteChanged();
                    GroupChatCommand.RaiseCanExecuteChanged();
                    ActivateGroupCommand.RaiseCanExecuteChanged();
                    LeaveGroupCommand.RaiseCanExecuteChanged();
                    JoinGroupCommand.RaiseCanExecuteChanged();
                    RefreshGroupCommand.RaiseCanExecuteChanged();
                    _ = LoadSelectedGroupAsync();
                }
            }
        }

        public bool HasSelectedGroup => SelectedGroup is not null;
        public string SelectedGroupName => SelectedGroup?.Name ?? "Select a group.";

        public Bitmap? SelectedGroupImage
        {
            get => _selectedGroupImage;
            private set
            {
                if (SetProperty(ref _selectedGroupImage, value))
                {
                    OnPropertyChanged(nameof(HasSelectedGroupImage));
                }
            }
        }

        public bool HasSelectedGroupImage => SelectedGroupImage is not null;
        public string SelectedGroupImageAlt => $"Group picture of {SelectedGroupName}";

        public string GroupCharter
        {
            get => _groupCharter;
            private set => SetProperty(ref _groupCharter, value);
        }

        public string GroupStats
        {
            get => _groupStats;
            private set => SetProperty(ref _groupStats, value);
        }

        public string GroupMembership
        {
            get => _groupMembership;
            private set => SetProperty(ref _groupMembership, value);
        }

        public string GroupEnrollment
        {
            get => _groupEnrollment;
            private set => SetProperty(ref _groupEnrollment, value);
        }

        public string GroupStatus
        {
            get => _groupStatus;
            private set => SetProperty(ref _groupStatus, value);
        }

        public string GroupImageStatus
        {
            get => _groupImageStatus;
            private set => SetProperty(ref _groupImageStatus, value);
        }

        public ProfilePickItemViewModel? SelectedPick
        {
            get => _selectedPick;
            set
            {
                if (SetProperty(ref _selectedPick, value))
                {
                    OnPropertyChanged(nameof(HasSelectedPick));
                    OnPropertyChanged(nameof(SelectedPickName));
                    TeleportToPickCommand.RaiseCanExecuteChanged();
                    EditPickCommand.RaiseCanExecuteChanged();
                    DeletePickCommand.RaiseCanExecuteChanged();
                    _ = LoadSelectedPickAsync();
                }
            }
        }

        public bool HasSelectedPick => SelectedPick is not null;
        public string SelectedPickName => SelectedPick?.Name ?? "Select a pick.";

        public Bitmap? PickSnapshot
        {
            get => _pickSnapshot;
            private set
            {
                if (SetProperty(ref _pickSnapshot, value))
                {
                    OnPropertyChanged(nameof(HasPickSnapshot));
                }
            }
        }

        public bool HasPickSnapshot => PickSnapshot is not null;
        public string PickSnapshotAlt => $"Pick picture of {SelectedPickName}";

        public string PickDescription
        {
            get => _pickDescription;
            private set => SetProperty(ref _pickDescription, value);
        }

        public string PickLocation
        {
            get => _pickLocation;
            private set => SetProperty(ref _pickLocation, value);
        }

        public string PickStatus
        {
            get => _pickStatus;
            private set => SetProperty(ref _pickStatus, value);
        }

        public AsyncRelayCommand LoadCommand { get; }
        public AsyncRelayCommand SaveAboutCommand { get; }
        public AsyncRelayCommand SaveFirstLifeCommand { get; }
        public AsyncRelayCommand SaveNotesCommand { get; }
        public AsyncRelayCommand SavePrivacyCommand { get; }
        public AsyncRelayCommand UploadAvatarImageCommand { get; }
        public AsyncRelayCommand RemoveAvatarImageCommand { get; }
        public AsyncRelayCommand UploadFirstLifeImageCommand { get; }
        public AsyncRelayCommand RemoveFirstLifeImageCommand { get; }
        public RelayCommand OpenGroupInfoCommand { get; }
        public AsyncRelayCommand GroupChatCommand { get; }
        public AsyncRelayCommand ActivateGroupCommand { get; }
        public AsyncRelayCommand LeaveGroupCommand { get; }
        public AsyncRelayCommand JoinGroupCommand { get; }
        public AsyncRelayCommand RefreshGroupCommand { get; }
        public AsyncRelayCommand TeleportToPickCommand { get; }
        public AsyncRelayCommand NewPickCommand { get; }
        public AsyncRelayCommand EditPickCommand { get; }

        /// <summary>"Set to Current Location" (LLPanelProfilePick::onClickSetLocation).</summary>
        public AsyncRelayCommand MovePickHereCommand { get; }
        public AsyncRelayCommand DeletePickCommand { get; }

        public Func<ProfileImageKind, Task<byte[]?>>? PickProfileImageBytesAsync { get; set; }

        /// <summary>Asks for a pick's name, text and picture; the window supplies it.</summary>
        public Func<string, string, Guid, Task<PickEditResult?>>? EditPickDialog { get; set; }

        public ProfileClassifiedsViewModel Classifieds { get; }

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null || AgentId == Guid.Empty)
            {
                ErrorMessage = "Sign in to Second Life first.";
                Status = string.Empty;
                IsLoading = false;
                return;
            }

            IsLoading = true;
            ErrorMessage = string.Empty;
            Status = "Loading profile…";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var token = timeout.Token;

                AgentProfileDocument? document = null;
                ResidentProfile? legacy = null;
                try
                {
                    document = await client.Avatar.GetAgentProfileAsync(AgentId, token).ConfigureAwait(true);
                    About = document.SlAboutText ?? string.Empty;
                    FirstLifeAbout = document.FlAboutText ?? string.Empty;
                    Notes = document.Notes ?? string.Empty;
                    ApplyMemberSince(ParseMemberSince(document.MemberSince));
                    SetAccountType(document.CustomerType);
                    Online = OnlineStatusOf(document.Online, IsSelf || _owner.FriendSharesOnline(AgentId));
                    HideAge = document.HideAge ?? false;
                    AllowPublish = document.AllowPublish;
                    CanEditHideAge = document.HideAge is not null;
                    CanEditAllowPublish = true;
                    CanEditAbout = IsSelf;
                    SetPartner(document.PartnerId, string.Empty);
                }
                catch (Exception)
                {
                    legacy = await client.Avatar.GetProfileAsync(AgentId, token).ConfigureAwait(true);
                    About = legacy.About ?? string.Empty;
                    FirstLifeAbout = legacy.FirstLifeAbout ?? string.Empty;
                    Notes = legacy.Notes;
                    ApplyMemberSince(legacy.MemberSince);
                    SetAccountType(legacy.CustomerType);
                    Online = OnlineStatusOf(legacy.Online, IsSelf || _owner.FriendSharesOnline(AgentId));
                    HideAge = legacy.HideAge ?? false;
                    AllowPublish = legacy.AllowPublish ?? false;
                    CanEditHideAge = legacy.HideAge is not null;
                    CanEditAllowPublish = legacy.AllowPublish is not null;
                    CanEditAbout = IsSelf;
                    SetPartner(legacy.PartnerId ?? Guid.Empty, string.Empty);
                }

                if (HideAge == true && IsSelf == false)
                {
                    MemberSince = "Hidden";
                }

                await ResolveProfileNameAsync(client, token).ConfigureAwait(true);
                await ResolvePartnerNameAsync(client, token).ConfigureAwait(true);
                UpdateFriendState();
                PopulateGroups(document, legacy);
                PopulatePicks(document);
                _avatarImageId = document?.SlImageId ?? legacy?.ImageId ?? Guid.Empty;
                _firstLifeImageId = document?.FlImageId ?? legacy?.FirstLifeImageId ?? Guid.Empty;
                await LoadImagesAsync(client, _avatarImageId, _firstLifeImageId, token).ConfigureAwait(true);

                Status = "Profile loaded.";
                _owner.Announcer.Announce($"Profile for {DisplayName} loaded.", AnnouncementPriority.Polite);
                SelectedGroup = ProfileGroups.FirstOrDefault();
                SelectedPick = ProfilePicks.FirstOrDefault();
                _ = Classifieds.LoadAsync();
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Profile could not be loaded.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsLoading = false;
            }
        }

        private async Task ResolveProfileNameAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                var name = await client.Names.GetAsync(AgentId, token).ConfigureAwait(true);
                if (string.IsNullOrWhiteSpace(name.Username) == false)
                {
                    _username = name.Username;
                }

                if (string.IsNullOrWhiteSpace(name.DisplayName) == false && name.DisplayName != "??")
                {
                    _profileDisplayName = name.DisplayName;
                }

                if (string.IsNullOrWhiteSpace(_legacyName) || _legacyName == "Resolving name…")
                {
                    _legacyName = ViewerNameFormatter.LegacyFromUsername(name.Username);
                }

                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(IdentityDetail));
                OnPropertyChanged(nameof(HasIdentityDetail));
                OnPropertyChanged(nameof(WindowTitle));
                OnPropertyChanged(nameof(AvatarImageAlt));
                OnPropertyChanged(nameof(FirstLifeImageAlt));
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                // The profile remains usable with the name supplied by the roster.
            }
        }

        private void PopulateGroups(AgentProfileDocument? document, ResidentProfile? legacy)
        {
            ProfileGroups.Clear();
            if (document is not null)
            {
                foreach (var group in document.Groups)
                {
                    ProfileGroups.Add(new ProfileGroupItemViewModel(group.GroupId, group.Name, group.InsigniaId));
                }
            }
            else if (legacy?.Groups is { } groups)
            {
                foreach (var group in groups)
                {
                    ProfileGroups.Add(new ProfileGroupItemViewModel(group.Id, group.Name, group.ImageId ?? Guid.Empty));
                }
            }

            OnPropertyChanged(nameof(GroupsSummary));
        }

        private void PopulatePicks(AgentProfileDocument? document)
        {
            ProfilePicks.Clear();
            if (document is not null)
            {
                foreach (var pick in document.Picks)
                {
                    ProfilePicks.Add(new ProfilePickItemViewModel(pick.PickId, pick.Name));
                }
            }

            OnPropertyChanged(nameof(PicksSummary));
        }

        private async Task LoadImagesAsync(
            SecondLifeClient client,
            Guid avatarImageId,
            Guid firstLifeImageId,
            CancellationToken token)
        {
            AvatarImage = null;
            FirstLifeImage = null;
            var loaded = 0;
            if (avatarImageId != Guid.Empty)
            {
                AvatarImage = await _owner.Textures.GetTextureAsync(client, avatarImageId, token).ConfigureAwait(true);
                if (AvatarImage is not null)
                {
                    loaded++;
                }
            }

            if (firstLifeImageId != Guid.Empty && firstLifeImageId != avatarImageId)
            {
                FirstLifeImage = await _owner.Textures.GetTextureAsync(client, firstLifeImageId, token).ConfigureAwait(true);
                if (FirstLifeImage is not null)
                {
                    loaded++;
                }
            }

            ImageStatus = loaded == 0 ? "No profile pictures were available." : "Profile pictures loaded.";
        }

        private async Task LoadSelectedGroupAsync()
        {
            _groupLoadCancellation?.Cancel();
            _groupLoadCancellation?.Dispose();
            _groupLoadCancellation = null;
            var group = SelectedGroup;
            if (group is null)
            {
                SelectedGroupImage = null;
                GroupImageStatus = string.Empty;
                GroupCharter = string.Empty;
                GroupStats = string.Empty;
                GroupMembership = string.Empty;
                GroupEnrollment = string.Empty;
                GroupStatus = string.Empty;
                _selectedGroupIsMember = false;
                _selectedGroupOpenEnrollment = false;
                RaiseGroupCommands();
                return;
            }

            SelectedGroupImage = null;
            _selectedGroupImageId = Guid.Empty;
            GroupImageStatus = string.Empty;
            GroupCharter = "Loading group information…";
            GroupStats = string.Empty;
            GroupMembership = string.Empty;
            GroupEnrollment = string.Empty;
            GroupStatus = "Loading group information…";
            _selectedGroupIsMember = false;
            _selectedGroupOpenEnrollment = false;
            RaiseGroupCommands();
            var client = _owner.Client;
            if (client is null)
            {
                GroupStatus = "Sign in to view group information.";
                return;
            }

            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
            _groupLoadCancellation = cancellation;
            var token = cancellation.Token;
            try
            {
                var profile = await client.Groups.GetProfileAsync(group.GroupId, token).ConfigureAwait(true);
                var insigniaId = group.InsigniaId != Guid.Empty ? group.InsigniaId : profile.Settings.InsigniaId;
                _selectedGroupImageId = insigniaId;
                if (insigniaId != Guid.Empty)
                {
                    SelectedGroupImage = await _owner.Textures.GetTextureAsync(client, insigniaId, token).ConfigureAwait(true);
                }

                GroupImageStatus = SelectedGroupImage is null
                    ? (insigniaId == Guid.Empty
                        ? "No group picture is available."
                        : "The group picture could not be loaded.")
                    : string.Empty;
                GroupCharter = string.IsNullOrWhiteSpace(profile.Settings.Charter)
                    ? "No charter is shown."
                    : profile.Settings.Charter;
                GroupStats = $"{profile.MemberCount:N0} members, {profile.RoleCount:N0} roles, L${profile.Balance:N0} balance.";
                // Membership comes from the agent's own group list. GroupProfileReply powers are a
                // role mask and must not make Leave/Activate available for a group we only view.
                _selectedGroupIsMember = client.Groups.Memberships.Any(membership => membership.GroupId == group.GroupId);
                _selectedGroupOpenEnrollment = profile.Settings.OpenEnrollment;
                _selectedGroupFee = profile.Settings.EnrollmentFee;
                var title = string.IsNullOrWhiteSpace(profile.MemberTitle) ? "none" : profile.MemberTitle;
                GroupMembership = _selectedGroupIsMember
                    ? $"You are a member. Title: {title}. Powers {profile.Powers:X}."
                    : "You are not a member of this group.";
                GroupEnrollment = profile.Settings.OpenEnrollment
                    ? $"Open enrollment; joining fee L${profile.Settings.EnrollmentFee:N0}."
                    : $"Invitation only; joining fee L${profile.Settings.EnrollmentFee:N0}.";
                GroupStatus = "Group information loaded.";
                RaiseGroupCommands();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                if (token.IsCancellationRequested == false)
                {
                    GroupStatus = ErrorText.Describe(exception);
                }
            }
            finally
            {
                if (ReferenceEquals(_groupLoadCancellation, cancellation) == true)
                {
                    _groupLoadCancellation = null;
                }

                cancellation.Dispose();
            }
        }

        private async Task LoadSelectedPickAsync()
        {
            _pickLoadCancellation?.Cancel();
            _pickLoadCancellation?.Dispose();
            _pickLoadCancellation = null;
            var pickItem = SelectedPick;
            if (pickItem is null)
            {
                _selectedPickData = null;
                PickSnapshot = null;
                PickDescription = string.Empty;
                PickLocation = string.Empty;
                PickStatus = string.Empty;
                RaisePickCommands();
                return;
            }

            _selectedPickData = null;
            PickSnapshot = null;
            PickDescription = string.Empty;
            PickLocation = string.Empty;
            PickStatus = "Loading pick…";
            var client = _owner.Client;
            if (client is null)
            {
                PickStatus = "Sign in to view picks.";
                return;
            }

            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
            _pickLoadCancellation = cancellation;
            var token = cancellation.Token;
            try
            {
                var pick = await client.Avatar.GetPickAsync(AgentId, pickItem.PickId, token).ConfigureAwait(true);
                if (string.IsNullOrWhiteSpace(pick.SimName) && pick.ParcelId != Guid.Empty)
                {
                    try
                    {
                        var parcel = await client.Parcels.RequestParcelInfoAsync(pick.ParcelId, token).ConfigureAwait(true);
                        if (string.IsNullOrWhiteSpace(parcel.SimName) == false)
                        {
                            pick = pick with { SimName = parcel.SimName };
                        }
                    }
                    catch (Exception) when (token.IsCancellationRequested == false)
                    {
                        // The pick's own region name remains the fallback when the parcel lookup fails.
                    }
                }

                _selectedPickData = pick;
                PickDescription = pick.Description;
                var spot = $"({Math.Floor(PickPlace.InRegion(pick.PositionX)):0}, {Math.Floor(PickPlace.InRegion(pick.PositionY)):0}, {pick.PositionZ:0})";
                PickLocation = string.IsNullOrWhiteSpace(pick.SimName) ? spot : $"{pick.SimName} {spot}";
                // The pick data is already usable at this point; a missing or broken snapshot
                // must not leave the Teleport button disabled.
                RaisePickCommands();
                PickStatus = "Pick loaded.";
                if (pick.SnapshotId != Guid.Empty)
                {
                    try
                    {
                        PickSnapshot = await _owner.Textures.GetTextureAsync(client, pick.SnapshotId, token).ConfigureAwait(true);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        PickStatus = $"Pick loaded, but its snapshot could not be loaded: {ErrorText.Describe(exception)}";
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                if (token.IsCancellationRequested == false)
                {
                    PickStatus = ErrorText.Describe(exception);
                }
            }
            finally
            {
                if (ReferenceEquals(_pickLoadCancellation, cancellation) == true)
                {
                    _pickLoadCancellation = null;
                }

                cancellation.Dispose();
            }
        }

        private void RaiseGroupCommands()
        {
            ActivateGroupCommand.RaiseCanExecuteChanged();
            LeaveGroupCommand.RaiseCanExecuteChanged();
            JoinGroupCommand.RaiseCanExecuteChanged();
            RefreshGroupCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(SelectedGroupImageAlt));
        }

        private void RaisePickCommands()
        {
            TeleportToPickCommand.RaiseCanExecuteChanged();
            EditPickCommand.RaiseCanExecuteChanged();
            MovePickHereCommand.RaiseCanExecuteChanged();
            DeletePickCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(PickSnapshotAlt));
        }

        private void OpenSelectedGroupInfo()
        {
            if (SelectedGroup is { } group)
            {
                _owner.RequestGroupInfo(group.GroupId, group.Name);
            }
        }

        private async Task GroupChatAsync()
        {
            if (SelectedGroup is { } group)
            {
                await _owner.OpenGroupChatByIdAsync(group.GroupId, group.Name).ConfigureAwait(true);
            }
        }

        private async Task ActivateGroupAsync()
        {
            if (SelectedGroup is { } group)
            {
                await _owner.ActivateGroupByIdAsync(group.GroupId, group.Name).ConfigureAwait(true);
            }
        }

        private async Task LeaveGroupAsync()
        {
            if (SelectedGroup is { } group)
            {
                await _owner.LeaveGroupByIdAsync(group.GroupId, group.Name).ConfigureAwait(true);
                await LoadSelectedGroupAsync().ConfigureAwait(true);
            }
        }

        private async Task JoinGroupAsync()
        {
            if (SelectedGroup is not { } group)
            {
                return;
            }

            try
            {
                if (await _owner.JoinGroupAsync(group.GroupId, group.Name, _selectedGroupFee).ConfigureAwait(true) == false)
                {
                    return;
                }

                GroupStatus = $"Joined {group.Name}.";
                await LoadSelectedGroupAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task TeleportToPickAsync()
        {
            if (_selectedPickData is not { SimName.Length: > 0 } pick)
            {
                return;
            }

            try
            {
                PickStatus = $"Teleporting to {pick.SimName}…";
                await _owner.TeleportToRegionPointAsync(
                    pick.SimName,
                    PickPlace.InRegion(pick.PositionX),
                    PickPlace.InRegion(pick.PositionY),
                    pick.PositionZ).ConfigureAwait(true);
                PickStatus = $"Teleporting to {pick.SimName}.";
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task NewPickAsync()
        {
            // A new pick is made of the place the avatar is at (llpanelprofilepicks.cpp:1090 under @showloc)
            if (EditPickDialog is null || _owner.RlvPermits(RlvViewerFeature.LocationDetails) == false)
            {
                return;
            }

            var client = _owner.Client;
            if (client is null || _owner.PickPlaceHere() is not { } place)
            {
                PickStatus = "The region has not reported your position yet.";
                return;
            }

            // It starts with the parcel's name, text and picture (LLPanelProfilePicks::onClickNewBtn)
            var result = await EditPickDialog(place.Name, place.Description, place.SnapshotId).ConfigureAwait(true);
            if (result is null || string.IsNullOrWhiteSpace(result.Name))
            {
                return;
            }

            try
            {
                var pick = await client.Avatar.SavePickAsync(new AvatarPickDraft(
                    result.Name.Trim(),
                    result.Description,
                    result.SnapshotId,
                    place.GlobalX,
                    place.GlobalY,
                    place.GlobalZ)).ConfigureAwait(true);
                var item = new ProfilePickItemViewModel(pick.PickId, pick.Name);
                ProfilePicks.Add(item);
                OnPropertyChanged(nameof(PicksSummary));
                SelectedPick = item;
                PickStatus = "Pick created.";
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task EditSelectedPickAsync()
        {
            if (EditPickDialog is null || _selectedPickData is not { } pick)
            {
                return;
            }

            var result = await EditPickDialog(pick.Name, pick.Description, pick.SnapshotId).ConfigureAwait(true);
            if (result is null || string.IsNullOrWhiteSpace(result.Name))
            {
                return;
            }

            try
            {
                var client = _owner.Client;
                if (client is null)
                {
                    return;
                }

                var saved = await client.Avatar.SavePickAsync(new AvatarPickDraft(
                    result.Name.Trim(),
                    result.Description,
                    result.SnapshotId,
                    pick.PositionX,
                    pick.PositionY,
                    pick.PositionZ,
                    pick.Enabled,
                    pick.ParcelId), pick.PickId).ConfigureAwait(true);
                SelectedPick?.ApplyName(saved.Name);
                PickStatus = "Pick saved.";
                await LoadSelectedPickAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task MovePickHereAsync()
        {
            if (_selectedPickData is not { } pick || SelectedPick is not { } item || _owner.Client is not { } client || _owner.ConfirmAsync is not { } confirm)
            {
                return;
            }

            if (_owner.PickPlaceHere() is not { } place)
            {
                PickStatus = "The region has not reported your position yet.";
                return;
            }

            if (await confirm($"Move the pick {item.Name} to {place.Name}?", "Its name, text and picture stay as they are.").ConfigureAwait(true) == false)
            {
                return;
            }

            try
            {
                var parcelId = await _owner.ParcelIdHereAsync().ConfigureAwait(true);
                await client.Avatar.SavePickAsync(
                    new AvatarPickDraft(pick.Name, pick.Description, pick.SnapshotId, place.GlobalX, place.GlobalY, place.GlobalZ, pick.Enabled, parcelId),
                    pick.PickId,
                    _owner.SessionToken).ConfigureAwait(true);
                await LoadSelectedPickAsync().ConfigureAwait(true);
                PickStatus = "Pick moved here.";
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task DeletePickAsync()
        {
            if (_selectedPickData is not { } pick || SelectedPick is not { } item || _owner.ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await _owner.ConfirmAsync(
                $"Delete pick {item.Name}?",
                "This removes the pick from your profile.").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                var client = _owner.Client;
                if (client is null)
                {
                    return;
                }

                // Gone from the list at once (llpanelprofilepicks.cpp, callbackDeletePick): the grid tells nothing about a pick that
                // is deleted, so being sure takes until the question for it runs out
                var place = ProfilePicks.IndexOf(item);
                ProfilePicks.Remove(item);
                OnPropertyChanged(nameof(PicksSummary));
                SelectedPick = ProfilePicks.FirstOrDefault();
                PickStatus = "Pick deleted.";
                try
                {
                    await client.Avatar.DeletePickAsync(pick.PickId, _owner.SessionToken).ConfigureAwait(true);
                }
                catch (AvatarPropertiesException)
                {
                    if (ProfilePicks.All(known => known.PickId != item.PickId))
                    {
                        ProfilePicks.Insert(Math.Clamp(place, 0, ProfilePicks.Count), item);
                        OnPropertyChanged(nameof(PicksSummary));
                    }

                    PickStatus = $"{item.Name} could not be deleted.";
                    _owner.Announcer.Announce(PickStatus, AnnouncementPriority.Assertive);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task UploadImageAsync(ProfileImageKind kind)
        {
            var client = _owner.Client;
            if (client is null || PickProfileImageBytesAsync is null)
            {
                return;
            }

            var bytes = await PickProfileImageBytesAsync(kind).ConfigureAwait(true);
            if (bytes is null)
            {
                return;
            }

            try
            {
                ImageStatus = "Encoding and uploading picture…";
                var jpeg2000 = await Task.Run(() => ProfileImageEncoding.EncodeToJpeg2000(bytes)).ConfigureAwait(true);
                var profile = await client.Avatar.UploadProfileImageAsync(jpeg2000, kind, _owner.SessionToken).ConfigureAwait(true);
                if (kind == ProfileImageKind.SecondLife)
                {
                    _avatarImageId = profile.ImageId ?? Guid.Empty;
                }
                else
                {
                    _firstLifeImageId = profile.FirstLifeImageId ?? Guid.Empty;
                }

                await LoadImagesAsync(client, _avatarImageId, _firstLifeImageId, _owner.SessionToken).ConfigureAwait(true);
                ImageStatus = "Profile picture uploaded.";
            }
            catch (ProfileImageUploadException error)
            {
                ImageStatus = $"Picture upload failed: {error.Code}" +
                    (string.IsNullOrWhiteSpace(error.Detail) ? "." : $": {error.Detail}");
                ErrorMessage = ImageStatus;
                _owner.Announcer.Announce(ImageStatus, AnnouncementPriority.Assertive);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task RemoveImageAsync(ProfileImageKind kind)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Avatar.RemoveProfileImageAsync(kind, _owner.SessionToken).ConfigureAwait(true);
                if (kind == ProfileImageKind.SecondLife)
                {
                    _avatarImageId = Guid.Empty;
                    AvatarImage = null;
                }
                else
                {
                    _firstLifeImageId = Guid.Empty;
                    FirstLifeImage = null;
                }

                ImageStatus = "Profile picture removed.";
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task SavePrivacyAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            ErrorMessage = string.Empty;
            var saved = false;
            var skippedHideAge = false;
            try
            {
                if (CanEditHideAge)
                {
                    try
                    {
                        await client.Avatar.SetHideAgeAsync(HideAge, _owner.SessionToken).ConfigureAwait(true);
                        saved = true;
                    }
                    catch (ResidentProfileException error) when (error.Code == "ResidentProfileSettingUnavailable")
                    {
                        CanEditHideAge = false;
                        skippedHideAge = true;
                    }
                }

                if (CanEditAllowPublish)
                {
                    await client.Avatar.SetAllowPublishAsync(AllowPublish, _owner.SessionToken).ConfigureAwait(true);
                    saved = true;
                }

                Status = skippedHideAge
                    ? "Search visibility saved. This server does not support hiding your age."
                    : saved
                        ? "Profile privacy updated."
                        : "No privacy settings changed.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// Saves one of the texts and shows it once the grid has it. Nothing here changes before that, so what was typed is
        /// still where it was typed. Returns what went wrong, or an empty text.
        /// </summary>
        public async Task<string> SaveTextAsync(ResidentProfileField field, string text)
        {
            if (_owner.Client is not { } client)
            {
                return "You are not signed in.";
            }

            try
            {
                switch (field)
                {
                    case ResidentProfileField.SecondLifeDescription when IsSelf:
                        About = (await client.Avatar.SetAboutAsync(text, _owner.SessionToken).ConfigureAwait(true)).About ?? text;
                        break;
                    case ResidentProfileField.FirstLifeDescription when IsSelf:
                        FirstLifeAbout = (await client.Avatar.SetFirstLifeAboutAsync(text, _owner.SessionToken).ConfigureAwait(true)).FirstLifeAbout ?? text;
                        break;
                    case ResidentProfileField.Notes:
                        Notes = (await client.Avatar.SetNotesAsync(AgentId, text, _owner.SessionToken).ConfigureAwait(true)).Notes;
                        _owner.ForgetPersonCard(AgentId);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(field));
                }

                return string.Empty;
            }
            catch (Exception exception) when (exception is not ArgumentOutOfRangeException)
            {
                return ErrorText.Describe(exception);
            }
        }

        private async Task SaveAboutAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var profile = await client.Avatar.SetAboutAsync(About, _owner.SessionToken).ConfigureAwait(true);
                About = profile.About ?? About;
                _owner.Announcer.Announce("Profile description saved.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task SaveFirstLifeAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var profile = await client.Avatar.SetFirstLifeAboutAsync(FirstLifeAbout, _owner.SessionToken).ConfigureAwait(true);
                FirstLifeAbout = profile.FirstLifeAbout ?? FirstLifeAbout;
                _owner.Announcer.Announce("First life description saved.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task SaveNotesAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var profile = await client.Avatar.SetNotesAsync(AgentId, Notes, _owner.SessionToken).ConfigureAwait(true);
                Notes = profile.Notes;
                _owner.ForgetPersonCard(AgentId);
                _owner.Announcer.Announce("Private notes saved.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private void OnFriendsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            UpdateFriendState();
        }

        public void Detach()
        {
            _owner.NameFormatChanged -= OnNameFormatChanged;
            _owner.PropertyChanged -= OnOwnerPropertyChanged;
            _owner.Friends.CollectionChanged -= OnFriendsCollectionChanged;
            _groupLoadCancellation?.Cancel();
            _groupLoadCancellation?.Dispose();
            _pickLoadCancellation?.Cancel();
            _pickLoadCancellation?.Dispose();
            Classifieds.Detach();
        }

        private void OnNameFormatChanged(object? sender, EventArgs e)
        {
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(AvatarImageAlt));
            OnPropertyChanged(nameof(FirstLifeImageAlt));
            OnPropertyChanged(nameof(SelectedGroupImageAlt));
            OnPropertyChanged(nameof(PickSnapshotAlt));
        }

        private static DateTimeOffset? ParseMemberSince(string? value)
        {
            return string.IsNullOrWhiteSpace(value) == false && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) == true
                ? parsed
                : null;
        }

        private void ApplyMemberSince(DateTimeOffset? since)
        {
            _memberSinceDate = since;
            if (since is null)
            {
                MemberSince = "Unknown";
                return;
            }

            // The day in UTC, as the official profile shows it (panel_profile_secondlife.xml:17-21)
            var start = since.Value.UtcDateTime.Date;
            var now = TrueTime.UtcNow.UtcDateTime.Date;
            var totalDays = Math.Max(0, (int)(now - start).TotalDays);
            MemberSince = $"{start:d}\n({AccountAge.Text(DateOnly.FromDateTime(start), DateOnly.FromDateTime(now))}; {totalDays:N0} days)";
        }

        private async Task ResolvePartnerNameAsync(SecondLifeClient client, CancellationToken token)
        {
            if (_partnerId == Guid.Empty)
            {
                return;
            }

            try
            {
                var name = await client.Names.GetAsync(_partnerId, token).ConfigureAwait(true);
                var legacy = string.IsNullOrWhiteSpace(name.Username)
                    ? name.DisplayName
                    : ViewerNameFormatter.LegacyFromUsername(name.Username);
                SetPartner(_partnerId, string.IsNullOrWhiteSpace(legacy) ? "Resolving name…" : legacy);
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                SetPartner(_partnerId, "Resolving name…");
            }
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            Status = "The profile operation failed.";
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }
    }
}
