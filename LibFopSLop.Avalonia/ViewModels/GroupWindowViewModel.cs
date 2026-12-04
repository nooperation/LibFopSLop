using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed class GroupMemberRow
    {
        public GroupMemberRow(Guid agentId, string name, string title, bool isOwner, string onlineStatus = "", ulong powers = 0)
        {
            AgentId = agentId;
            Name = name;
            Title = title;
            IsOwner = isOwner;
            OnlineStatus = onlineStatus;
            Powers = powers;
        }

        public Guid AgentId { get; }
        public string Name { get; }
        public string Title { get; }
        public bool IsOwner { get; }
        public string OnlineStatus { get; }
        public ulong Powers { get; }
        public bool IsOnline => string.Equals(OnlineStatus, "Online", StringComparison.OrdinalIgnoreCase);
        public string StatusText => IsOwner ? "Owner" : IsOnline ? "Online" : OnlineStatus.Length > 0 ? OnlineStatus : string.Empty;
        public string DisplayName => IsOwner ? $"{Name} (owner)" : Name;
        public string AccessibleName => $"{Name}{(IsOwner ? ", owner" : string.Empty)}{(Title.Length > 0 ? $", title {Title}" : string.Empty)}{(IsOnline ? ", online" : string.Empty)}";
    }

    public sealed class GroupRoleRow
    {
        public GroupRoleRow(SimGroupRole role)
        {
            Role = role;
        }

        public SimGroupRole Role { get; }
        public Guid Id => Role.Id;
        public string Name => string.IsNullOrWhiteSpace(Role.Name) ? "(unnamed role)" : Role.Name;
        public string Title => Role.Title;
        public uint MemberCount => Role.MemberCount;
        public string DisplayName => Title.Length > 0 && string.Equals(Title, Name, StringComparison.CurrentCultureIgnoreCase) == false
            ? $"{Name} — {Title}"
            : Name;
        public string AccessibleName => $"{Name}, role, {Role.MemberCount} member{(Role.MemberCount == 1 ? string.Empty : "s")}{(Title.Length > 0 ? $", title {Title}" : string.Empty)}";
    }

    public sealed class GroupExperienceRow
    {
        public GroupExperienceRow(ExperienceRow experience)
        {
            Experience = experience;
        }

        public ExperienceRow Experience { get; }
        public Guid Id => Experience.PublicId;
        public string Name => Experience.Name;
        public string Description => Experience.Description;
        public string MaturityText => Experience.Mature == true ? "Mature" : "General";
        public string AccessibleName => $"{Name}, experience, {MaturityText}";
    }

    public sealed class GroupParcelRow
    {
        public GroupParcelRow(string name, string region, int area, string status)
        {
            Name = name;
            Region = region;
            Area = area;
            Status = status;
        }

        public string Name { get; }
        public string Region { get; }
        public int Area { get; }
        public string Status { get; }
        public string DisplayName => $"{Name} — {Area:N0} m²";
        public string AccessibleName => $"{Name}, {Area:N0} square metres, {Region}, {Status}";
    }

    public sealed class GroupNoticeRow
    {
        public GroupNoticeRow(GroupNoticeSummary notice)
        {
            Notice = notice;
        }

        public GroupNoticeSummary Notice { get; }
        public string Subject => Notice.Subject;
        public string Sender => Notice.SenderName;
        public string SentText => Notice.SentAt.ToLocalTime().ToString("g");
        public string AttachmentText => Notice.HasAttachment ? "Has attachment" : string.Empty;
        public string AccessibleName => $"Notice {Notice.Subject}, from {Notice.SenderName}, {SentText}{(Notice.HasAttachment ? ", with attachment" : string.Empty)}";
    }

    /// <summary>Group information, members, notices, and group actions.</summary>
    public sealed class GroupWindowViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _charter = string.Empty;
        private string _memberCount = string.Empty;
        private string _roleCount = string.Empty;
        private string _balance = string.Empty;
        private string _membership = string.Empty;
        private string _enrollment = string.Empty;
        private string _status = "Loading group…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private GroupNoticeRow? _selectedNotice;
        private GroupNoticeEvent? _selectedNoticeDetail;
        private string _noticeDetailTitle = string.Empty;
        private string _noticeDetail = string.Empty;
        private bool _hasNoticeAttachment;
        private string _noticeAttachmentName = string.Empty;
        private int _noticeAttachmentAssetType;
        private Guid _noticeAttachmentTransactionId;
        private bool _showNoticeAttachment;
        private string _noticeSubject = string.Empty;
        private string _noticeBody = string.Empty;
        private bool _isMember;
        private bool _openEnrollment;
        private int _enrollmentFee;
        private Bitmap? _groupImage;
        private Guid _groupImageId;
        private string _groupImageStatus = string.Empty;
        private Guid _ownerId;
        private string _ownerName = "Resolving…";
        private string _founderText = string.Empty;
        private string _myRoleText = string.Empty;
        private bool _acceptNotices;
        private bool _listInProfile;
        private string _contributionText = "0";
        private string _settingsStatus = string.Empty;
        private GroupRoleRow? _selectedRole;
        private GroupMemberRow? _selectedMember;
        private string _membersStatus = string.Empty;
        private string _rolesStatus = string.Empty;
        private bool _membersLoading;
        private bool _rolesLoading;
        private string _accountSummaryText = "Loading the group account…";
        private string _landStatus = string.Empty;
        private GroupExperienceRow? _selectedExperience;
        private bool _autoLoadMembersQueued;

        public GroupWindowViewModel(MainViewModel owner, Guid groupId, string groupName)
        {
            _owner = owner;
            GroupId = groupId;
            GroupName = groupName;
            RefreshCommand = new AsyncRelayCommand(LoadInfoAsync, () => !IsBusy, ReportError);
            LoadMembersCommand = new AsyncRelayCommand(() => LoadMembersAsync(500), () => !IsBusy, ReportError);
            LoadRolesCommand = new AsyncRelayCommand(LoadRolesAsync, () => !IsBusy, ReportError);
            RequestNoticesCommand = new AsyncRelayCommand(RequestNoticesAsync, () => _owner.Client is not null, ReportError);
            OpenChatCommand = new AsyncRelayCommand(() => _owner.OpenGroupChatByIdAsync(GroupId, GroupName));
            ActivateCommand = new AsyncRelayCommand(() => _owner.ActivateGroupByIdAsync(GroupId, GroupName), () => IsMember);
            LeaveCommand = new AsyncRelayCommand(() => _owner.LeaveGroupByIdAsync(GroupId, GroupName), () => IsMember);
            JoinCommand = new AsyncRelayCommand(JoinAsync, () => IsMember == false && _openEnrollment, ReportError);
            SendNoticeCommand = new AsyncRelayCommand(SendNoticeAsync, () => IsMember && NoticeSubject.Trim().Length > 0, ReportError);
            SaveSettingsCommand = new AsyncRelayCommand(SaveSettingsAsync, () => IsMember && !IsBusy, ReportError);
            AssignRoleCommand = new AsyncRelayCommand(() => ChangeRoleAsync(add: true), () => CanChangeRole, ReportError);
            RemoveRoleCommand = new AsyncRelayCommand(() => ChangeRoleAsync(add: false), () => CanChangeRole, ReportError);
            SelectTitleCommand = new AsyncRelayCommand(SelectTitleAsync, () => IsMember && SelectedRole is not null, ReportError);
            EjectMemberCommand = new AsyncRelayCommand(EjectMemberAsync, () => CanModerateMember, ReportError);
            BanMemberCommand = new AsyncRelayCommand(() => SetMemberBannedAsync(banned: true), () => CanModerateMember, ReportError);
            UnbanMemberCommand = new AsyncRelayCommand(() => SetMemberBannedAsync(banned: false), () => CanModerateMember, ReportError);
            LoadAccountCommand = new AsyncRelayCommand(LoadAccountAsync, () => IsMember && !IsBusy, ReportError);
            LoadExperiencesCommand = new AsyncRelayCommand(LoadExperiencesAsync, () => IsMember && !IsBusy, ReportError);
            ToggleNoticeAttachmentCommand = new RelayCommand(
                () => ShowNoticeAttachment = !ShowNoticeAttachment,
                () => HasNoticeAttachment);
            ReceiveNoticeAttachmentCommand = new RelayCommand(
                ReceiveNoticeAttachment,
                () => _selectedNoticeDetail is { AttachmentTransactionId: var transaction } && transaction != Guid.Empty);
            _owner.GroupNoticesUpdated += OnGroupNoticesUpdated;
            _owner.GroupNoticeDetailReceived += OnGroupNoticeDetailReceived;
        }

        public Guid GroupId { get; }
        public string GroupName { get; }
        public MainViewModel Owner => _owner;
        public string WindowTitle => $"Group — {GroupName}";

        public ObservableCollection<GroupMemberRow> Members { get; } = [];
        public ObservableCollection<GroupNoticeRow> Notices { get; } = [];
        public ObservableCollection<GroupRoleRow> Roles { get; } = [];
        public ObservableCollection<GroupParcelRow> GroupParcels { get; } = [];
        public ObservableCollection<GroupExperienceRow> Experiences { get; } = [];

        public string Charter
        {
            get => _charter;
            private set => SetProperty(ref _charter, value);
        }

        public string MemberCount
        {
            get => _memberCount;
            private set => SetProperty(ref _memberCount, value);
        }

        public string RoleCount
        {
            get => _roleCount;
            private set => SetProperty(ref _roleCount, value);
        }

        public string Balance
        {
            get => _balance;
            private set => SetProperty(ref _balance, value);
        }

        public string Membership
        {
            get => _membership;
            private set => SetProperty(ref _membership, value);
        }

        public string Enrollment
        {
            get => _enrollment;
            private set => SetProperty(ref _enrollment, value);
        }

        public Guid OwnerId
        {
            get => _ownerId;
            private set => SetProperty(ref _ownerId, value);
        }

        public string OwnerName
        {
            get => _ownerName;
            private set => SetProperty(ref _ownerName, value);
        }

        public string FounderText
        {
            get => _founderText;
            private set => SetProperty(ref _founderText, value);
        }

        public string MyRoleText
        {
            get => _myRoleText;
            private set => SetProperty(ref _myRoleText, value);
        }

        public bool AcceptNotices
        {
            get => _acceptNotices;
            set => SetProperty(ref _acceptNotices, value);
        }

        public bool ListInProfile
        {
            get => _listInProfile;
            set => SetProperty(ref _listInProfile, value);
        }

        public string ContributionText
        {
            get => _contributionText;
            set => SetProperty(ref _contributionText, value);
        }

        public string SettingsStatus
        {
            get => _settingsStatus;
            private set => SetProperty(ref _settingsStatus, value);
        }

        public string MembersStatus
        {
            get => _membersStatus;
            private set => SetProperty(ref _membersStatus, value);
        }

        public string RolesStatus
        {
            get => _rolesStatus;
            private set => SetProperty(ref _rolesStatus, value);
        }

        public GroupRoleRow? SelectedRole
        {
            get => _selectedRole;
            set
            {
                if (SetProperty(ref _selectedRole, value))
                {
                    OnPropertyChanged(nameof(CanChangeRole));
                    OnPropertyChanged(nameof(SelectedRolePowersText));
                    RaiseMemberCommands();
                }
            }
        }

        public GroupMemberRow? SelectedMember
        {
            get => _selectedMember;
            set
            {
                if (SetProperty(ref _selectedMember, value))
                {
                    OnPropertyChanged(nameof(CanChangeRole));
                    OnPropertyChanged(nameof(CanModerateMember));
                    OnPropertyChanged(nameof(SelectedMemberPowersText));
                    RaiseMemberCommands();
                }
            }
        }

        public string SelectedRolePowersText => SelectedRole is null
            ? "Select a role to see its powers."
            : $"{SelectedRole.Name}: powers {SelectedRole.Role.Powers:X}.";
        public string SelectedMemberPowersText => SelectedMember is null
            ? "Select a member to manage their roles."
            : $"{SelectedMember.Name}: powers {SelectedMember.Powers:X}.";
        public bool CanChangeRole => IsMember && SelectedRole is not null && SelectedMember is not null && !IsBusy;
        public bool CanModerateMember => IsMember && SelectedMember is not null && !IsBusy;

        public string AccountSummaryText
        {
            get => _accountSummaryText;
            private set => SetProperty(ref _accountSummaryText, value);
        }

        public string LandStatus
        {
            get => _landStatus;
            private set => SetProperty(ref _landStatus, value);
        }

        public GroupExperienceRow? SelectedExperience
        {
            get => _selectedExperience;
            set
            {
                if (SetProperty(ref _selectedExperience, value))
                {
                    OnPropertyChanged(nameof(HasSelectedExperience));
                    OnPropertyChanged(nameof(SelectedExperienceSummary));
                }
            }
        }

        public bool HasSelectedExperience => SelectedExperience is not null;
        public string SelectedExperienceSummary => SelectedExperience is null
            ? "Select an experience to see its profile."
            : $"{SelectedExperience.Name}\n\n{SelectedExperience.Description}\n\n{SelectedExperience.MaturityText} experience.";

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

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    RefreshCommand.RaiseCanExecuteChanged();
                    LoadMembersCommand.RaiseCanExecuteChanged();
                    LoadRolesCommand.RaiseCanExecuteChanged();
                    SaveSettingsCommand.RaiseCanExecuteChanged();
                    LoadAccountCommand.RaiseCanExecuteChanged();
                    LoadExperiencesCommand.RaiseCanExecuteChanged();
                    RaiseMemberCommands();
                }
            }
        }

        public bool IsMember
        {
            get => _isMember;
            private set
            {
                if (SetProperty(ref _isMember, value))
                {
                    ActivateCommand.RaiseCanExecuteChanged();
                    LeaveCommand.RaiseCanExecuteChanged();
                    JoinCommand.RaiseCanExecuteChanged();
                    SendNoticeCommand.RaiseCanExecuteChanged();
                    SaveSettingsCommand.RaiseCanExecuteChanged();
                    LoadAccountCommand.RaiseCanExecuteChanged();
                    LoadExperiencesCommand.RaiseCanExecuteChanged();
                    RaiseMemberCommands();
                }
            }
        }

        public GroupNoticeRow? SelectedNotice
        {
            get => _selectedNotice;
            set
            {
                if (SetProperty(ref _selectedNotice, value) == false)
                {
                    return;
                }

                ResetNoticeAttachment(value?.Notice.HasAttachment == true);
                if (value is not null)
                {
                    _ = RequestNoticeDetailAsync(value);
                }
            }
        }

        public string NoticeDetailTitle
        {
            get => _noticeDetailTitle;
            private set
            {
                if (SetProperty(ref _noticeDetailTitle, value))
                {
                    OnPropertyChanged(nameof(HasNoticeDetailTitle));
                }
            }
        }

        public bool HasNoticeDetailTitle => NoticeDetailTitle.Length > 0;

        public string NoticeDetail
        {
            get => _noticeDetail;
            private set => SetProperty(ref _noticeDetail, value);
        }

        public bool HasNoticeAttachment
        {
            get => _hasNoticeAttachment;
            private set
            {
                if (SetProperty(ref _hasNoticeAttachment, value))
                {
                    OnPropertyChanged(nameof(NoticeAttachmentTypeText));
                    OnPropertyChanged(nameof(NoticeAttachmentVisibilityText));
                    ToggleNoticeAttachmentCommand.RaiseCanExecuteChanged();
                    ReceiveNoticeAttachmentCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string NoticeAttachmentName
        {
            get => _noticeAttachmentName;
            private set
            {
                if (SetProperty(ref _noticeAttachmentName, value))
                {
                    OnPropertyChanged(nameof(NoticeAttachmentTypeText));
                }
            }
        }

        public string NoticeAttachmentTypeText => HasNoticeAttachment == false
            ? string.Empty
            : string.IsNullOrWhiteSpace(NoticeAttachmentName) && _noticeAttachmentTransactionId == Guid.Empty
                ? "Loading attachment details…"
                : $"{(string.IsNullOrWhiteSpace(NoticeAttachmentName) ? "Attachment" : NoticeAttachmentName)} — {InventoryText.AssetKind(_noticeAttachmentAssetType, null)}";

        public bool ShowNoticeAttachment
        {
            get => _showNoticeAttachment;
            set
            {
                if (SetProperty(ref _showNoticeAttachment, value))
                {
                    OnPropertyChanged(nameof(NoticeAttachmentVisibilityText));
                }
            }
        }

        public string NoticeAttachmentVisibilityText => ShowNoticeAttachment ? "Hide attachment" : "Show attachment";

        public string NoticeSubject
        {
            get => _noticeSubject;
            set
            {
                if (SetProperty(ref _noticeSubject, value))
                {
                    SendNoticeCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string NoticeBody
        {
            get => _noticeBody;
            set => SetProperty(ref _noticeBody, value);
        }

        public Bitmap? GroupImage
        {
            get => _groupImage;
            private set
            {
                if (SetProperty(ref _groupImage, value))
                {
                    OnPropertyChanged(nameof(HasGroupImage));
                }
            }
        }

        public bool HasGroupImage => GroupImage is not null;
        public string GroupImageAlt => $"Group picture of {GroupName}";
        public Guid GroupImageAssetId => _groupImageId;

        public string GroupImageStatus
        {
            get => _groupImageStatus;
            private set => SetProperty(ref _groupImageStatus, value);
        }

        public AsyncRelayCommand RefreshCommand { get; }
        public AsyncRelayCommand LoadMembersCommand { get; }
        public AsyncRelayCommand LoadRolesCommand { get; }
        public AsyncRelayCommand RequestNoticesCommand { get; }
        public AsyncRelayCommand OpenChatCommand { get; }
        public AsyncRelayCommand ActivateCommand { get; }
        public AsyncRelayCommand LeaveCommand { get; }
        public AsyncRelayCommand JoinCommand { get; }
        public AsyncRelayCommand SendNoticeCommand { get; }
        public AsyncRelayCommand SaveSettingsCommand { get; }
        public AsyncRelayCommand AssignRoleCommand { get; }
        public AsyncRelayCommand RemoveRoleCommand { get; }
        public AsyncRelayCommand SelectTitleCommand { get; }
        public AsyncRelayCommand EjectMemberCommand { get; }
        public AsyncRelayCommand BanMemberCommand { get; }
        public AsyncRelayCommand UnbanMemberCommand { get; }
        public AsyncRelayCommand LoadAccountCommand { get; }
        public AsyncRelayCommand LoadExperiencesCommand { get; }
        public RelayCommand ToggleNoticeAttachmentCommand { get; }
        public RelayCommand ReceiveNoticeAttachmentCommand { get; }

        public async Task LoadInfoAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Loading group information…";
            IsMember = false;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var profile = await client.Groups.GetProfileAsync(GroupId, timeout.Token).ConfigureAwait(true);
                Charter = string.IsNullOrWhiteSpace(profile.Settings.Charter) ? "No charter is shown." : profile.Settings.Charter;
                MemberCount = $"{profile.MemberCount:N0} members";
                RoleCount = $"{profile.RoleCount:N0} roles";
                Balance = $"Group balance L${profile.Balance:N0}";
                IsMember = client.Groups.Memberships.Any(membership => membership.GroupId == GroupId);
                _openEnrollment = profile.Settings.OpenEnrollment;
                _enrollmentFee = profile.Settings.EnrollmentFee;
                JoinCommand.RaiseCanExecuteChanged();
                GroupImage = null;
                _groupImageId = profile.Settings.InsigniaId;
                GroupImageStatus = string.Empty;
                if (profile.Settings.InsigniaId != Guid.Empty)
                {
                    try
                    {
                        GroupImage = await _owner.Textures.GetTextureAsync(client, profile.Settings.InsigniaId, timeout.Token).ConfigureAwait(true);
                    }
                    catch (Exception)
                    {
                        GroupImageStatus = "The group picture could not be loaded.";
                    }
                }

                if (GroupImage is null && GroupImageStatus.Length == 0)
                {
                    GroupImageStatus = profile.Settings.InsigniaId == Guid.Empty
                        ? "No group picture is available."
                        : "The group picture could not be loaded.";
                }

                var memberTitle = string.IsNullOrWhiteSpace(profile.MemberTitle) ? "none" : profile.MemberTitle;
                Membership = IsMember == true
                    ? $"Your title: {memberTitle}. Powers {profile.Powers:X}."
                    : "You are not a member of this group.";
                MyRoleText = IsMember == true ? $"Your role title: {memberTitle}." : "You are not a member.";
                var membership = client.Groups.Memberships.FirstOrDefault(entry => entry.GroupId == GroupId);
                AcceptNotices = membership?.AcceptNotices ?? false;
                ListInProfile = membership?.ListInProfile ?? false;
                ContributionText = (membership?.Contribution ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
                OwnerId = profile.FounderId;
                OwnerName = "Resolving…";
                FounderText = string.Empty;
                if (profile.FounderId != Guid.Empty)
                {
                    try
                    {
                        var founder = await client.Names.ResolveAgentNameAsync(profile.FounderId, timeout.Token).ConfigureAwait(true);
                        OwnerName = founder.FullName;
                        FounderText = $"Founded by {founder.FullName}.";
                    }
                    catch (Exception) when (timeout.IsCancellationRequested == false)
                    {
                        OwnerName = "Unknown founder";
                    }
                }
                else
                {
                    OwnerName = "No founder is recorded";
                }

                Enrollment = profile.Settings.OpenEnrollment
                    ? $"Open enrollment; joining fee L${profile.Settings.EnrollmentFee:N0}."
                    : $"Invitation only; joining fee L${profile.Settings.EnrollmentFee:N0}.";
                Status = "Group information loaded.";
                _owner.Announcer.Announce($"Group information for {profile.Name} loaded.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Group information could not be loaded.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }

            if (_autoLoadMembersQueued == false && ErrorMessage.Length == 0)
            {
                _autoLoadMembersQueued = true;
                _ = LoadInitialRosterAsync();
            }
        }

        private async Task LoadInitialRosterAsync()
        {
            try
            {
                await LoadMembersAsync(100).ConfigureAwait(true);
                await LoadRolesAsync().ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The group information itself remains available if the roster cannot be read.
            }
        }

        private async Task JoinAsync()
        {
            var client = _owner.Client;
            if (client is null || _owner.ConfirmAsync is null)
            {
                return;
            }

            var fee = _enrollmentFee;
            var confirmed = await _owner.ConfirmAsync(
                $"Join {GroupName}?",
                fee > 0 ? $"Joining costs L${fee:N0}." : "Join this group?").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Groups.JoinAsync(GroupId, fee, _owner.SessionToken).ConfigureAwait(true);
                Status = $"Joined {GroupName}.";
                _autoLoadMembersQueued = false;
                await LoadInfoAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task LoadMembersAsync(int limit = 500)
        {
            var client = _owner.Client;
            if (client is null || _membersLoading)
            {
                return;
            }

            _membersLoading = true;
            IsBusy = true;
            ErrorMessage = string.Empty;
            MembersStatus = "Loading group members…";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                var members = await client.Groups.GetMembersAsync(GroupId, timeout.Token).ConfigureAwait(true);
                var subset = members.Take(limit).ToArray();
                var names = new Dictionary<Guid, string>();
                var ids = subset.Select(member => member.AgentId).Distinct().ToArray();
                for (var offset = 0; offset < ids.Length; offset += 100)
                {
                    var batch = ids.Skip(offset).Take(100).ToArray();
                    var resolved = await client.Names.ResolveAgentNamesAsync(batch, timeout.Token).ConfigureAwait(true);
                    foreach (var name in resolved)
                    {
                        names[name.AgentId] = name.FullName;
                    }
                }

                IReadOnlyDictionary<Guid, AvatarDisplayName> displayNames = new Dictionary<Guid, AvatarDisplayName>();
                try
                {
                    displayNames = await _owner.GetDisplayNamesAsync(ids, timeout.Token).ConfigureAwait(true);
                }
                catch (Exception)
                {
                    // Legacy member names remain available when display names are unavailable.
                }

                Members.Clear();
                SelectedMember = null;
                var rows = subset
                    .Select(member =>
                    {
                        var legacy = names.GetValueOrDefault(member.AgentId, member.AgentId.ToString());
                        var display = displayNames.GetValueOrDefault(member.AgentId);
                        var shown = _owner.FormatResidentName(legacy, display?.Username, display?.DisplayName);
                        return new GroupMemberRow(
                            member.AgentId,
                            shown,
                            member.Title,
                            member.IsOwner,
                            member.OnlineStatus,
                            member.Powers);
                    })
                    .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase);
                foreach (var row in rows)
                {
                    Members.Add(row);
                }

                var owner = Members.FirstOrDefault(row => row.IsOwner);
                if (owner is not null)
                {
                    OwnerId = owner.AgentId;
                    OwnerName = owner.Name;
                    FounderText = $"Group owner: {owner.Name}.";
                }

                var shownCount = $"Loaded {Members.Count} members";
                var limitText = members.Count > limit ? $" (showing the first {limit})" : string.Empty;
                MembersStatus = shownCount + limitText + ".";
                Status = MembersStatus;
                _owner.Announcer.Announce(shownCount + ".", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                MembersStatus = "Group members could not be loaded.";
                Status = MembersStatus;
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                _membersLoading = false;
                IsBusy = false;
            }
        }

        private async Task LoadRolesAsync()
        {
            var client = _owner.Client;
            if (client is null || _rolesLoading)
            {
                return;
            }

            _rolesLoading = true;
            IsBusy = true;
            RolesStatus = "Loading group roles…";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                var roles = await client.Groups.GetRolesAsync(GroupId, timeout.Token).ConfigureAwait(true);
                Roles.Clear();
                SelectedRole = null;
                foreach (var role in roles.OrderBy(role => role.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Roles.Add(new GroupRoleRow(role));
                }

                RolesStatus = $"{Roles.Count} role{(Roles.Count == 1 ? string.Empty : "s")}.";
                Status = RolesStatus;
            }
            catch (Exception exception)
            {
                RolesStatus = "Group roles could not be loaded.";
                ErrorMessage = ErrorText.Describe(exception);
            }
            finally
            {
                _rolesLoading = false;
                IsBusy = false;
            }
        }

        private async Task SaveSettingsAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            if (int.TryParse(ContributionText, out var contribution) == false || contribution < 0)
            {
                SettingsStatus = "The contribution must be a whole number of square metres, zero or greater.";
                return;
            }

            try
            {
                SettingsStatus = "Saving your group settings…";
                await client.Groups.SetAcceptNoticesAsync(GroupId, AcceptNotices, ListInProfile, _owner.SessionToken).ConfigureAwait(true);
                await client.Groups.SetContributionAsync(GroupId, contribution, _owner.SessionToken).ConfigureAwait(true);
                SettingsStatus = "Your group settings were saved.";
                _owner.Announcer.Announce(SettingsStatus, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
                SettingsStatus = "Your group settings could not be saved.";
            }
        }

        private async Task ChangeRoleAsync(bool add)
        {
            var client = _owner.Client;
            if (client is null || SelectedRole is not { } role || SelectedMember is not { } member || _owner.ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await _owner.ConfirmAsync(
                add ? "Add role to member?" : "Remove role from member?",
                add
                    ? $"Give {member.Name} the role {role.Name}?"
                    : $"Remove the role {role.Name} from {member.Name}?").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Groups
                    .SetRoleMembershipAsync(GroupId, role.Id, member.AgentId, add, _owner.SessionToken)
                    .ConfigureAwait(true);
                Status = add
                    ? $"Added {role.Name} to {member.Name}."
                    : $"Removed {role.Name} from {member.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task SelectTitleAsync()
        {
            var client = _owner.Client;
            if (client is null || SelectedRole is not { } role)
            {
                return;
            }

            try
            {
                await client.Groups.SelectTitleAsync(GroupId, role.Id, _owner.SessionToken).ConfigureAwait(true);
                MyRoleText = $"Your role title: {role.Title}.";
                Status = $"Your group title is now {role.Title}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task EjectMemberAsync()
        {
            var client = _owner.Client;
            if (client is null || SelectedMember is not { } member || _owner.ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await _owner.ConfirmAsync(
                "Eject group member?",
                $"Remove {member.Name} from {GroupName}?").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Groups.EjectMemberAsync(GroupId, member.AgentId, _owner.SessionToken).ConfigureAwait(true);
                Members.Remove(member);
                SelectedMember = null;
                Status = $"Ejected {member.Name} from the group.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task SetMemberBannedAsync(bool banned)
        {
            var client = _owner.Client;
            if (client is null || SelectedMember is not { } member || _owner.ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await _owner.ConfirmAsync(
                banned ? "Ban group member?" : "Remove group ban?",
                banned
                    ? $"Ban {member.Name} from {GroupName}? They will be removed and cannot rejoin while banned."
                    : $"Allow {member.Name} to rejoin {GroupName}?").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Groups.SetBanAsync(GroupId, member.AgentId, banned, _owner.SessionToken).ConfigureAwait(true);
                Status = banned
                    ? $"Banned {member.Name} from the group."
                    : $"Removed the group ban for {member.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task LoadAccountAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            LandStatus = "Loading group land and money…";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var summary = await client.Groups.GetAccountSummaryAsync(GroupId, cancellationToken: timeout.Token)
                    .WaitAsync(TimeSpan.FromSeconds(35), _owner.SessionToken)
                    .ConfigureAwait(true);
                AccountSummaryText = string.Join(Environment.NewLine, new[]
                {
                    $"Balance: L${summary.Balance:N0}",
                    $"Credits this period: L${summary.TotalCredits:N0}; debits: L${summary.TotalDebits:N0}.",
                    $"Land tax: L${summary.LandTaxCurrent:N0} now, L${summary.LandTaxEstimate:N0} estimated.",
                    $"Object tax: L${summary.ObjectTaxCurrent:N0} now, L${summary.ObjectTaxEstimate:N0} estimated.",
                    $"Light tax: L${summary.LightTaxCurrent:N0} now, L${summary.LightTaxEstimate:N0} estimated.",
                    $"Group tax: L${summary.GroupTaxCurrent:N0} now, L${summary.GroupTaxEstimate:N0} estimated.",
                    $"Parcel directory fees: L${summary.ParcelDirectoryFeeCurrent:N0} now, L${summary.ParcelDirectoryFeeEstimate:N0} estimated.",
                    $"Non-exempt members: {summary.NonExemptMembers:N0}.",
                    $"Last tax date: {summary.LastTaxDate}; next: {summary.TaxDate}.",
                });
                GroupParcels.Clear();
                if (_owner.CurrentParcel is { IsGroupOwned: true } parcel && parcel.GroupId == GroupId)
                {
                    GroupParcels.Add(new GroupParcelRow(
                        string.IsNullOrWhiteSpace(parcel.Name) ? "Unnamed parcel" : parcel.Name,
                        _owner.RegionName,
                        parcel.Area,
                        parcel.ForSale ? $"For sale L${parcel.SalePrice:N0}" : "Group owned"));
                }

                LandStatus = GroupParcels.Count == 0
                    ? "The group owns no parcel where you are standing. The grid service does not expose a complete group parcel list."
                    : $"Showing {GroupParcels.Count} group parcel{(GroupParcels.Count == 1 ? string.Empty : "s")} in this region.";
            }
            catch (Exception exception)
            {
                AccountSummaryText = "The group account summary is not available to you.";
                LandStatus = ErrorText.Describe(exception);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoadExperiencesAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var ids = await client.Experiences.GetGroupAsync(GroupId, timeout.Token).ConfigureAwait(true);
                IReadOnlyList<ExperienceRow> rows = ids.Count == 0
                    ? []
                    : await client.Experiences.GetManyAsync(ids.ToArray(), timeout.Token).ConfigureAwait(true);
                Experiences.Clear();
                SelectedExperience = null;
                foreach (var row in rows)
                {
                    Experiences.Add(new GroupExperienceRow(row));
                }

                SelectedExperience = Experiences.FirstOrDefault();
                Status = Experiences.Count == 0
                    ? "This group has no experiences."
                    : $"{Experiences.Count} group experience{(Experiences.Count == 1 ? string.Empty : "s")} loaded.";
            }
            catch (Exception exception)
            {
                Experiences.Clear();
                Status = "The group's experiences could not be loaded.";
                ErrorMessage = ErrorText.Describe(exception);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void RaiseMemberCommands()
        {
            AssignRoleCommand.RaiseCanExecuteChanged();
            RemoveRoleCommand.RaiseCanExecuteChanged();
            SelectTitleCommand.RaiseCanExecuteChanged();
            EjectMemberCommand.RaiseCanExecuteChanged();
            BanMemberCommand.RaiseCanExecuteChanged();
            UnbanMemberCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(CanChangeRole));
            OnPropertyChanged(nameof(CanModerateMember));
        }

        private async Task RequestNoticesAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Groups.RequestNoticeHistoryAsync(GroupId, _owner.SessionToken).ConfigureAwait(true);
                Status = "Requested group notices…";
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private void OnGroupNoticesUpdated(object? sender, MainViewModel.GroupNoticesPayload payload)
        {
            if (payload.GroupId != GroupId)
            {
                return;
            }

            Notices.Clear();
            foreach (var notice in payload.Notices.OrderByDescending(notice => notice.SentAt))
            {
                Notices.Add(new GroupNoticeRow(notice));
            }

            Status = $"{Notices.Count} group notices.";
            _owner.Announcer.Announce($"{Notices.Count} group notices loaded.", AnnouncementPriority.Polite);
        }

        private void ResetNoticeAttachment(bool hasAttachment)
        {
            _selectedNoticeDetail = null;
            _noticeAttachmentTransactionId = Guid.Empty;
            _noticeAttachmentAssetType = 0;
            NoticeAttachmentName = string.Empty;
            ShowNoticeAttachment = false;
            HasNoticeAttachment = hasAttachment;
            OnPropertyChanged(nameof(NoticeAttachmentTypeText));
            ReceiveNoticeAttachmentCommand.RaiseCanExecuteChanged();
        }

        private void ReceiveNoticeAttachment()
        {
            if (_selectedNoticeDetail is { } notice)
            {
                _owner.RequestGroupNoticeAttachmentOffer(notice);
            }
        }

        private async Task RequestNoticeDetailAsync(GroupNoticeRow row)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                Status = $"Loading notice {row.Subject}…";
                await client.Groups.RequestNoticeAsync(row.Notice.Id, _owner.SessionToken).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private void OnGroupNoticeDetailReceived(object? sender, GroupNoticeEvent notice)
        {
            // A requested notice arrives with an aux id that need not equal the group id and the
            // sender label can add "Resident"; match the selected notice by its subject instead.
            var matchesSelected = SelectedNotice is { } selected
                && string.Equals(selected.Notice.Subject, notice.Subject, StringComparison.Ordinal);
            if (notice.GroupId != GroupId && matchesSelected == false)
            {
                return;
            }

            _selectedNoticeDetail = notice;
            _noticeAttachmentAssetType = notice.AttachmentAssetType;
            _noticeAttachmentTransactionId = notice.AttachmentTransactionId;
            NoticeAttachmentName = notice.AttachmentName;
            HasNoticeAttachment = notice.HasAttachment;
            ShowNoticeAttachment = false;
            OnPropertyChanged(nameof(NoticeAttachmentTypeText));
            ReceiveNoticeAttachmentCommand.RaiseCanExecuteChanged();
            NoticeDetailTitle = $"{notice.Subject} — from {notice.SenderName}";
            NoticeDetail = notice.Text;
            Status = "Notice loaded.";
            _owner.Announcer.Announce($"Notice {notice.Subject}. {notice.Text}", AnnouncementPriority.Polite);
        }

        private async Task SendNoticeAsync()
        {
            var client = _owner.Client;
            if (client is null || _owner.ConfirmAsync is null)
            {
                return;
            }

            var subject = NoticeSubject.Trim();
            if (subject.Length == 0)
            {
                return;
            }

            var confirmed = await _owner.ConfirmAsync(
                "Send group notice?",
                $"Send \"{subject}\" to every member of {GroupName}? This cannot be undone.").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Groups.SendNoticeAsync(GroupId, subject, NoticeBody, _owner.SessionToken).ConfigureAwait(true);
                NoticeSubject = string.Empty;
                NoticeBody = string.Empty;
                Status = "Group notice sent.";
                _owner.Announcer.Announce("Group notice sent.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public void Detach()
        {
            _owner.GroupNoticesUpdated -= OnGroupNoticesUpdated;
            _owner.GroupNoticeDetailReceived -= OnGroupNoticeDetailReceived;
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }
    }
}
