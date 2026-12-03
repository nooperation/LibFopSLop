using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Media.Imaging;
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

    public sealed record PickEditResult(string Name, string Description);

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
        private string _memberSince = string.Empty;
        private string _online = string.Empty;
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
            NewPickCommand = new AsyncRelayCommand(NewPickAsync, () => IsSelf && IsLoading == false, ReportError);
            EditPickCommand = new AsyncRelayCommand(EditSelectedPickAsync, () => IsSelf && _selectedPickData is not null, ReportError);
            DeletePickCommand = new AsyncRelayCommand(DeletePickAsync, () => IsSelf && _selectedPickData is not null, ReportError);

            _owner.NameFormatChanged += OnNameFormatChanged;
        }

        public Guid AgentId { get; }
        public bool IsSelf { get; }

        public string DisplayName => _owner.FormatResidentName(_legacyName, _username, _profileDisplayName);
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
            private set => SetProperty(ref _online, value);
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
        public AsyncRelayCommand DeletePickCommand { get; }

        public Func<ProfileImageKind, Task<byte[]?>>? PickProfileImageBytesAsync { get; set; }
        public Func<string?, string?, Task<PickEditResult?>>? EditPickDialog { get; set; }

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
                    MemberSince = FormatMemberSince(document.MemberSince);
                    Online = document.Online ? "Online" : "Offline";
                    HideAge = document.HideAge ?? false;
                    AllowPublish = document.AllowPublish;
                    CanEditHideAge = document.HideAge is not null;
                    CanEditAllowPublish = true;
                    CanEditAbout = IsSelf;
                }
                catch (Exception)
                {
                    legacy = await client.Avatar.GetProfileAsync(AgentId, token).ConfigureAwait(true);
                    About = legacy.About ?? string.Empty;
                    FirstLifeAbout = legacy.FirstLifeAbout ?? string.Empty;
                    Notes = legacy.Notes;
                    MemberSince = legacy.MemberSince is { } since
                        ? $"Member since {since.LocalDateTime:d}"
                        : "Member since unknown";
                    Online = legacy.Online is { } online ? (online ? "Online" : "Offline") : string.Empty;
                    HideAge = legacy.HideAge ?? false;
                    AllowPublish = legacy.AllowPublish ?? false;
                    CanEditHideAge = legacy.HideAge is not null;
                    CanEditAllowPublish = legacy.AllowPublish is not null;
                    CanEditAbout = IsSelf;
                }

                await ResolveProfileNameAsync(client, token).ConfigureAwait(true);
                PopulateGroups(document, legacy);
                PopulatePicks(document);
                _avatarImageId = document?.SlImageId ?? legacy?.ImageId ?? Guid.Empty;
                _firstLifeImageId = document?.FlImageId ?? legacy?.FirstLifeImageId ?? Guid.Empty;
                await LoadImagesAsync(client, _avatarImageId, _firstLifeImageId, token).ConfigureAwait(true);

                Status = "Profile loaded.";
                _owner.Announcer.Announce($"Profile for {DisplayName} loaded.", AnnouncementPriority.Polite);
                SelectedGroup = ProfileGroups.FirstOrDefault();
                SelectedPick = ProfilePicks.FirstOrDefault();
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
                PickLocation = string.IsNullOrWhiteSpace(pick.SimName)
                    ? $"({pick.PositionX:0}, {pick.PositionY:0}, {pick.PositionZ:0})"
                    : $"{pick.SimName} ({pick.PositionX:0}, {pick.PositionY:0}, {pick.PositionZ:0})";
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
            var client = _owner.Client;
            if (client is null || SelectedGroup is not { } group || _owner.ConfirmAsync is null)
            {
                return;
            }

            var fee = _selectedGroupFee;
            var confirmed = await _owner.ConfirmAsync(
                $"Join {group.Name}?",
                fee > 0 ? $"Joining costs L${fee:N0}." : "Join this group?").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Groups.JoinAsync(group.GroupId, fee, _owner.SessionToken).ConfigureAwait(true);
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
                    pick.PositionX,
                    pick.PositionY,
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
            if (EditPickDialog is null)
            {
                return;
            }

            var result = await EditPickDialog(null, null).ConfigureAwait(true);
            if (result is null || string.IsNullOrWhiteSpace(result.Name))
            {
                return;
            }

            var client = _owner.Client;
            var location = client?.Avatar.Location;
            if (client is null || location is null)
            {
                PickStatus = "The region has not reported your position yet.";
                return;
            }

            try
            {
                var position = location.Position;
                var pick = await client.Avatar.SavePickAsync(new AvatarPickDraft(
                    result.Name.Trim(),
                    result.Description,
                    Guid.Empty,
                    position.X,
                    position.Y,
                    position.Z)).ConfigureAwait(true);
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

            var result = await EditPickDialog(pick.Name, pick.Description).ConfigureAwait(true);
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
                    pick.SnapshotId,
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

                await client.Avatar.DeletePickAsync(pick.PickId, _owner.SessionToken).ConfigureAwait(true);
                ProfilePicks.Remove(item);
                OnPropertyChanged(nameof(PicksSummary));
                SelectedPick = ProfilePicks.FirstOrDefault();
                PickStatus = "Pick deleted.";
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
                _owner.Announcer.Announce("Private notes saved.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public void Detach()
        {
            _owner.NameFormatChanged -= OnNameFormatChanged;
            _groupLoadCancellation?.Cancel();
            _groupLoadCancellation?.Dispose();
            _pickLoadCancellation?.Cancel();
            _pickLoadCancellation?.Dispose();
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

        private static string FormatMemberSince(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "Member since unknown";
            }

            return DateTimeOffset.TryParse(value, out var parsed) == true
                ? $"Member since {parsed.LocalDateTime:d}"
                : $"Member since {value}";
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            Status = "The profile operation failed.";
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }
    }
}
