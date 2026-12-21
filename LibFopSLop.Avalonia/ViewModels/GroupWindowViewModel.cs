using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public enum GroupMemberSortColumn
    {
        Name,
        Title,
        LastLogin,
    }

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
        public string AccessibleName => $"{Name}{(IsOwner ? ", owner" : string.Empty)}{(Title.Length > 0 ? $", title {Title}" : string.Empty)}{(IsOwner == false && StatusText.Length > 0 ? $", {StatusText}" : string.Empty)}";

        /// <summary>Online members sort ahead of dated rows when the last-login column is descending.</summary>
        public long LastLoginSortKey => IsOnline
            ? DateTimeOffset.MaxValue.UtcTicks
            : DateTimeOffset.TryParse(OnlineStatus, out var parsed) ? parsed.UtcTicks : 0;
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
        public bool IsEveryoneRole => Id == Guid.Empty || string.Equals(Name, "Everyone", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One role checkbox in the selected member's Assigned Roles list.</summary>
    public sealed class GroupRoleAssignmentRow : ObservableObject
    {
        private readonly Func<GroupRoleAssignmentRow, bool, Task> _changed;
        private bool _isChecked;
        private bool _suppressChange;

        public GroupRoleAssignmentRow(
            GroupRoleRow role,
            bool isChecked,
            bool isEnabled,
            Func<GroupRoleAssignmentRow, bool, Task> changed)
        {
            Role = role;
            _isChecked = isChecked;
            IsEnabled = isEnabled;
            _changed = changed;
        }

        public GroupRoleRow Role { get; }
        public bool IsEnabled { get; }
        public string Name => Role.Name;
        public string AccessibleName => $"{Role.Name}, assigned role";

        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (SetProperty(ref _isChecked, value) && _suppressChange == false)
                {
                    _ = _changed(this, value);
                }
            }
        }

        /// <summary>Applies a server result without triggering another assignment request.</summary>
        public void SetCheckedWithoutChange(bool value)
        {
            _suppressChange = true;
            try
            {
                IsChecked = value;
            }
            finally
            {
                _suppressChange = false;
            }
        }
    }

    public sealed class GroupAbilityRow
    {
        public GroupAbilityRow(string name)
        {
            Name = name;
        }

        public string Name { get; }
        public string AccessibleName => $"{Name}, allowed";
    }

    /// <summary>Human-readable names for group role powers.</summary>
    public static class GroupPowerCatalog
    {
        public const ulong MemberInvite = 1UL << 1;
        public const ulong MemberEject = 1UL << 2;
        public const ulong RoleAssignMemberLimited = 1UL << 7;
        public const ulong RoleAssignMember = 1UL << 8;
        public const ulong RoleRemoveMember = 1UL << 9;
        public const ulong GroupBanAccess = 1UL << 51;

        public static IReadOnlyList<string> Describe(ulong powers)
        {
            var names = new List<string>();
            foreach (var (mask, name) in Abilities)
            {
                if ((powers & mask) != 0)
                {
                    names.Add(name);
                }
            }

            return names;
        }

        private static readonly (ulong Mask, string Name)[] Abilities =
        [
            (1UL << 1, "Invite people to the group"),
            (1UL << 2, "Eject members from the group"),
            (1UL << 3, "Change open enrollment and enrollment fee"),
            (1UL << 4, "Create roles"),
            (1UL << 5, "Delete roles"),
            (1UL << 6, "Change role names, titles, and descriptions"),
            (1UL << 7, "Assign members to their own roles"),
            (1UL << 8, "Assign members to any role"),
            (1UL << 9, "Remove members from roles"),
            (1UL << 10, "Change role abilities"),
            (1UL << 11, "Change group charter, insignia, and search listing"),
            (1UL << 12, "Deed and buy land for the group"),
            (1UL << 13, "Abandon group land"),
            (1UL << 14, "Set group land for sale"),
            (1UL << 15, "Subdivide and join parcels"),
            (1UL << 16, "Join group chat"),
            (1UL << 17, "Show group land in search and set category"),
            (1UL << 18, "Change parcel name, description, and maturity"),
            (1UL << 19, "Set landing point and teleport routing"),
            (1UL << 20, "Change parcel music and media"),
            (1UL << 21, "Toggle edit terrain"),
            (1UL << 22, "Change parcel options"),
            (1UL << 23, "Always allow edit terrain"),
            (1UL << 24, "Always allow flight"),
            (1UL << 25, "Always allow object creation"),
            (1UL << 26, "Always allow landmark creation"),
            (1UL << 27, "Use group voice chat"),
            (1UL << 28, "Set home on group land"),
            (1UL << 29, "Manage parcel access lists"),
            (1UL << 30, "Manage parcel ban lists"),
            (1UL << 31, "Manage parcel passes"),
            (1UL << 32, "Eject and freeze avatars on group land"),
            (1UL << 33, "Return group-set objects"),
            (1UL << 34, "Return non-group objects"),
            (1UL << 35, "Plant and move Linden trees"),
            (1UL << 36, "Deed objects to the group"),
            (1UL << 37, "Moderate group chat"),
            (1UL << 38, "Manipulate group-owned objects"),
            (1UL << 39, "Set group-owned objects for sale"),
            (1UL << 40, "Pay group liabilities and receive dividends"),
            (1UL << 41, "Host events on group land"),
            (1UL << 42, "Send group notices"),
            (1UL << 43, "Receive notices and view notice history"),
            (1UL << 46, "Change group environment"),
            (1UL << 47, "List the group in the member directory"),
            (1UL << 48, "Return group-owned objects"),
            (1UL << 49, "Administer group experiences"),
            (1UL << 50, "Create group experiences"),
            (1UL << 51, "Manage the group ban list"),
            (1UL << 52, "Post links in group chat"),
        ];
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
        private Guid _founderId;
        private string _founderName = string.Empty;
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
        private string _memberFilterText = string.Empty;
        private GroupMemberSortColumn _memberSortColumn = GroupMemberSortColumn.Name;
        private bool _memberSortDescending;
        private bool _isGeneralTabSelected = true;
        private bool _membersLoading;
        private bool _rolesLoading;
        private string _accountSummaryText = "Loading the group account…";
        private string _landStatus = string.Empty;
        private GroupExperienceRow? _selectedExperience;
        private bool _autoLoadMembersQueued;
        private readonly HashSet<GroupRoleMember> _roleMembers = [];
        private bool _roleMembersLoaded;
        private Guid _ownerRoleId;

        public GroupWindowViewModel(MainViewModel owner, Guid groupId, string groupName)
        {
            _owner = owner;
            GroupId = groupId;
            GroupName = groupName;
            RefreshCommand = new AsyncRelayCommand(LoadInfoAsync, () => !IsBusy, ReportError);
            LoadMembersCommand = new AsyncRelayCommand(LoadMembersAsync, () => !IsBusy, ReportError);
            LoadRolesCommand = new AsyncRelayCommand(LoadRolesAsync, () => !IsBusy, ReportError);
            RequestNoticesCommand = new AsyncRelayCommand(RequestNoticesAsync, () => _owner.Client is not null, ReportError);
            OpenChatCommand = new AsyncRelayCommand(() => _owner.OpenGroupChatByIdAsync(GroupId, GroupName));
            VoiceCallCommand = new AsyncRelayCommand(() => _owner.StartGroupVoiceCallAsync(GroupId, GroupName));
            ActivateCommand = new AsyncRelayCommand(() => _owner.ActivateGroupByIdAsync(GroupId, GroupName), () => IsMember);
            LeaveCommand = new AsyncRelayCommand(() => _owner.LeaveGroupByIdAsync(GroupId, GroupName), () => IsMember);
            JoinCommand = new AsyncRelayCommand(JoinAsync, () => IsMember == false && _openEnrollment, ReportError);
            SendNoticeCommand = new AsyncRelayCommand(SendNoticeAsync, () => IsMember && NoticeSubject.Trim().Length > 0, ReportError);
            SaveSettingsCommand = new AsyncRelayCommand(SaveSettingsAsync, () => IsMember && !IsBusy, ReportError);
            AssignRoleCommand = new AsyncRelayCommand(() => ChangeRoleAsync(add: true), () => CanChangeRole, ReportError);
            RemoveRoleCommand = new AsyncRelayCommand(() => ChangeRoleAsync(add: false), () => CanChangeRole, ReportError);
            SelectTitleCommand = new AsyncRelayCommand(SelectTitleAsync, () => IsMember && SelectedRole is not null, ReportError);
            EjectMemberCommand = new AsyncRelayCommand(EjectMemberAsync, () => CanEjectMember, ReportError);
            BanMemberCommand = new AsyncRelayCommand(() => SetMemberBannedAsync(banned: true), () => CanBanMember, ReportError);
            UnbanMemberCommand = new AsyncRelayCommand(() => SetMemberBannedAsync(banned: false), () => CanBanMember, ReportError);
            SortMembersByNameCommand = new RelayCommand(() => SortMembersBy(GroupMemberSortColumn.Name));
            SortMembersByTitleCommand = new RelayCommand(() => SortMembersBy(GroupMemberSortColumn.Title));
            SortMembersByLastLoginCommand = new RelayCommand(() => SortMembersBy(GroupMemberSortColumn.LastLogin));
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
        public ObservableCollection<GroupMemberRow> FilteredMembers { get; } = [];
        public ObservableCollection<GroupNoticeRow> Notices { get; } = [];
        public ObservableCollection<GroupRoleRow> Roles { get; } = [];
        public ObservableCollection<GroupRoleAssignmentRow> AssignedRoles { get; } = [];
        public ObservableCollection<GroupAbilityRow> MemberAbilities { get; } = [];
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

        public Guid FounderId
        {
            get => _founderId;
            private set
            {
                if (SetProperty(ref _founderId, value))
                {
                    OnPropertyChanged(nameof(HasFounder));
                }
            }
        }

        public string FounderName
        {
            get => _founderName;
            private set => SetProperty(ref _founderName, value);
        }

        public bool HasFounder => FounderId != Guid.Empty;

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

        public string MemberFilterText
        {
            get => _memberFilterText;
            set
            {
                if (SetProperty(ref _memberFilterText, value))
                {
                    ApplyMemberFilter();
                }
            }
        }

        public bool HasMemberFilter => MemberFilterText.Trim().Length > 0;

        public string MemberNameHeader => $"Name{SortGlyph(GroupMemberSortColumn.Name)}";
        public string MemberTitleHeader => $"Title{SortGlyph(GroupMemberSortColumn.Title)}";
        public string MemberLastLoginHeader => $"Last login / status{SortGlyph(GroupMemberSortColumn.LastLogin)}";
        public string MemberNameSortHelp => SortHelp(GroupMemberSortColumn.Name, "name");
        public string MemberTitleSortHelp => SortHelp(GroupMemberSortColumn.Title, "title");
        public string MemberLastLoginSortHelp => SortHelp(GroupMemberSortColumn.LastLogin, "last login or status");

        public string MemberFilterStatus => FilteredMembers.Count == Members.Count
            ? string.Empty
            : $"Showing {FilteredMembers.Count} of {Members.Count} members.";

        public bool IsGeneralTabSelected
        {
            get => _isGeneralTabSelected;
            set => SetProperty(ref _isGeneralTabSelected, value);
        }

        public string AssignedRolesTitle => $"Assigned roles ({AssignedRoles.Count(row => row.IsChecked)})";

        public string MemberAbilitiesTitle => $"Allowed abilities ({MemberAbilities.Count})";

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
                    OnPropertyChanged(nameof(HasSelectedMember));
                    OnPropertyChanged(nameof(SelectedMemberSummary));
                    OnPropertyChanged(nameof(MemberAbilitiesStatus));
                    OnPropertyChanged(nameof(CanChangeRole));
                    OnPropertyChanged(nameof(CanEjectMember));
                    OnPropertyChanged(nameof(CanBanMember));
                    OnPropertyChanged(nameof(CanModerateMember));
                    RebuildMemberRolePanels();
                    RaiseMemberCommands();
                }
            }
        }

        public bool HasSelectedMember => SelectedMember is not null;
        public string SelectedMemberSummary => SelectedMember is not { } member
            ? "Select a member to manage their roles and see allowed abilities."
            : member.Name;
        public string MemberAbilitiesStatus => SelectedMember is null
            ? "Select a member."
            : MemberAbilities.Count == 0
                ? "No abilities are granted by the assigned roles."
                : $"{MemberAbilities.Count} allowed abilit{(MemberAbilities.Count == 1 ? "y" : "ies")} from assigned roles.";
        public string RoleAssignmentsStatus => SelectedMember is null
            ? "Select a member."
            : _roleMembersLoaded == false
                ? "Assigned roles have not loaded."
                : $"{AssignedRoles.Count(row => row.IsChecked)} roles assigned.";
        public bool CanChangeRole => IsMember && SelectedRole is not null && SelectedMember is not null && !IsBusy;
        public bool CanInviteMember => IsMember && (MyPowers & GroupPowerCatalog.MemberInvite) != 0;
        public bool CanEjectMember => IsMember && SelectedMember is not null && !IsBusy
            && (MyPowers & GroupPowerCatalog.MemberEject) != 0;
        public bool CanBanMember => IsMember && SelectedMember is not null && !IsBusy
            && (MyPowers & GroupPowerCatalog.GroupBanAccess) != 0;
        public bool CanModerateMember => CanEjectMember || CanBanMember;

        private ulong MyPowers => _owner.Groups
            .FirstOrDefault(group => group.GroupId == GroupId)?.Powers ?? 0;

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
                    RaiseAdminCommands();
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
                    RaiseAdminCommands();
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

        /// <summary>The group profile's Call button (LLGroupActions::startCall).</summary>
        public AsyncRelayCommand VoiceCallCommand { get; }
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
        public RelayCommand SortMembersByNameCommand { get; }
        public RelayCommand SortMembersByTitleCommand { get; }
        public RelayCommand SortMembersByLastLoginCommand { get; }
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
                _ownerRoleId = profile.OwnerRoleId;
                Membership = IsMember == true
                    ? $"Your title: {memberTitle}."
                    : "You are not a member of this group.";
                RaiseAdminCommands();
                MyRoleText = IsMember == true ? $"Your role title: {memberTitle}." : "You are not a member.";
                var membership = client.Groups.Memberships.FirstOrDefault(entry => entry.GroupId == GroupId);
                AcceptNotices = membership?.AcceptNotices ?? false;
                ListInProfile = membership?.ListInProfile ?? false;
                ContributionText = (membership?.Contribution ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
                FounderId = profile.FounderId;
                FounderName = "Resolving…";
                FounderText = string.Empty;
                OwnerId = profile.FounderId;
                OwnerName = "Resolving…";
                if (profile.FounderId != Guid.Empty)
                {
                    try
                    {
                        var founder = await client.Names.ResolveAgentNameAsync(profile.FounderId, timeout.Token).ConfigureAwait(true);
                        FounderName = founder.FullName;
                        OwnerName = founder.FullName;
                    }
                    catch (Exception) when (timeout.IsCancellationRequested == false)
                    {
                        FounderName = "Unknown founder";
                        OwnerName = "Unknown founder";
                    }
                }
                else
                {
                    FounderName = string.Empty;
                    FounderText = "No founder is recorded.";
                    OwnerName = "No owner is recorded";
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
                await LoadMembersAsync().ConfigureAwait(true);
                await LoadRolesAsync().ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The group information itself remains available if the roster cannot be read.
            }
        }

        public async Task InviteMemberAsync(Guid invitee, string? residentName = null)
        {
            var client = _owner.Client;
            if (client is null || invitee == Guid.Empty)
            {
                Status = "Enter a resident name or UUID to invite.";
                return;
            }

            if (CanInviteMember == false)
            {
                Status = "You do not have permission to invite members to this group.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
                return;
            }

            var invitedName = string.IsNullOrWhiteSpace(residentName) ? invitee.ToString("D") : residentName;
            try
            {
                await client.Groups.InviteAsync(GroupId, invitee, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                Status = $"Invited {invitedName} to {GroupName}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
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

        private async Task LoadMembersAsync()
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
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                var members = await client.Groups.GetMembersAsync(GroupId, timeout.Token).ConfigureAwait(true);
                var subset = members.ToArray();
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

                ApplyMemberFilter();
                var owner = Members.FirstOrDefault(row => row.IsOwner);
                if (owner is not null)
                {
                    OwnerId = owner.AgentId;
                    OwnerName = owner.Name;
                }

                var shownCount = $"Loaded {Members.Count} members";
                MembersStatus = shownCount + ".";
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

                await LoadRoleMembershipsAsync(client, timeout.Token).ConfigureAwait(true);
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

        private async Task LoadRoleMembershipsAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                var pairs = await client.Groups.GetRoleMembersAsync(GroupId, token).ConfigureAwait(true);
                _roleMembers.Clear();
                foreach (var pair in pairs)
                {
                    _roleMembers.Add(pair);
                }

                _roleMembersLoaded = true;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _roleMembersLoaded = false;
                RolesStatus = "Roles loaded, but assigned roles could not be read.";
            }

            RebuildMemberRolePanels();
        }

        private void ApplyMemberFilter()
        {
            var filter = MemberFilterText.Trim();
            var matches = Members.Where(member =>
                filter.Length == 0
                || member.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                || member.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                || member.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                || member.StatusText.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
            var comparer = StringComparer.CurrentCultureIgnoreCase;
            var ordered = _memberSortColumn switch
            {
                GroupMemberSortColumn.Title => _memberSortDescending
                    ? matches.OrderByDescending(member => member.Title, comparer).ThenBy(member => member.Name, comparer)
                    : matches.OrderBy(member => member.Title, comparer).ThenBy(member => member.Name, comparer),
                GroupMemberSortColumn.LastLogin => _memberSortDescending
                    ? matches.OrderByDescending(member => member.LastLoginSortKey).ThenBy(member => member.Name, comparer)
                    : matches.OrderBy(member => member.LastLoginSortKey).ThenBy(member => member.Name, comparer),
                _ => _memberSortDescending
                    ? matches.OrderByDescending(member => member.Name, comparer)
                    : matches.OrderBy(member => member.Name, comparer),
            };

            FilteredMembers.Clear();
            foreach (var member in ordered)
            {
                FilteredMembers.Add(member);
            }

            if (SelectedMember is { } selected && FilteredMembers.Contains(selected) == false)
            {
                SelectedMember = null;
            }

            OnPropertyChanged(nameof(HasMemberFilter));
            OnPropertyChanged(nameof(MemberFilterStatus));
        }

        private void SortMembersBy(GroupMemberSortColumn column)
        {
            if (_memberSortColumn == column)
            {
                _memberSortDescending = !_memberSortDescending;
            }
            else
            {
                _memberSortColumn = column;
                _memberSortDescending = column == GroupMemberSortColumn.LastLogin;
            }

            OnPropertyChanged(nameof(MemberNameHeader));
            OnPropertyChanged(nameof(MemberTitleHeader));
            OnPropertyChanged(nameof(MemberLastLoginHeader));
            OnPropertyChanged(nameof(MemberNameSortHelp));
            OnPropertyChanged(nameof(MemberTitleSortHelp));
            OnPropertyChanged(nameof(MemberLastLoginSortHelp));
            ApplyMemberFilter();
        }

        private string SortGlyph(GroupMemberSortColumn column)
        {
            return _memberSortColumn == column
                ? _memberSortDescending ? " ▼" : " ▲"
                : string.Empty;
        }

        private string SortHelp(GroupMemberSortColumn column, string label)
        {
            if (_memberSortColumn != column)
            {
                return $"Sorts the member table by {label}.";
            }

            return $"The member table is sorted by {label} {(_memberSortDescending ? "descending" : "ascending")}. Activate to reverse the order.";
        }

        private void RebuildMemberRolePanels()
        {
            AssignedRoles.Clear();
            MemberAbilities.Clear();
            OnPropertyChanged(nameof(AssignedRolesTitle));
            OnPropertyChanged(nameof(MemberAbilitiesTitle));
            if (SelectedMember is not { } member)
            {
                OnPropertyChanged(nameof(MemberAbilitiesStatus));
                OnPropertyChanged(nameof(RoleAssignmentsStatus));
                return;
            }

            var canAssign = (MyPowers & (GroupPowerCatalog.RoleAssignMember | GroupPowerCatalog.RoleAssignMemberLimited)) != 0;
            var canRemove = (MyPowers & GroupPowerCatalog.RoleRemoveMember) != 0;
            foreach (var role in Roles)
            {
                var assigned = role.IsEveryoneRole
                    || (_roleMembersLoaded && _roleMembers.Contains(new GroupRoleMember(role.Id, member.AgentId)));
                var canChange = _roleMembersLoaded
                    && role.IsEveryoneRole == false
                    && role.Id != _ownerRoleId
                    && (assigned ? canRemove : canAssign);
                AssignedRoles.Add(new GroupRoleAssignmentRow(role, assigned, canChange, ChangeRoleAssignmentAsync));
            }

            RecomputeMemberAbilities(member);
            OnPropertyChanged(nameof(RoleAssignmentsStatus));
            OnPropertyChanged(nameof(AssignedRolesTitle));
            OnPropertyChanged(nameof(MemberAbilitiesTitle));
        }

        private async Task ChangeRoleAssignmentAsync(GroupRoleAssignmentRow row, bool assigned)
        {
            var client = _owner.Client;
            var member = SelectedMember;
            if (client is null || member is null || row.Role.IsEveryoneRole || row.Role.Id == _ownerRoleId)
            {
                row.SetCheckedWithoutChange(!assigned);
                return;
            }

            var pair = new GroupRoleMember(row.Role.Id, member.AgentId);
            try
            {
                await client.Groups
                    .SetRoleMembershipAsync(GroupId, row.Role.Id, member.AgentId, assigned, _owner.SessionToken)
                    .ConfigureAwait(true);
                if (assigned)
                {
                    _roleMembers.Add(pair);
                }
                else
                {
                    _roleMembers.Remove(pair);
                }

                if (ReferenceEquals(SelectedMember, member))
                {
                    RecomputeMemberAbilities(member);
                    OnPropertyChanged(nameof(RoleAssignmentsStatus));
                    OnPropertyChanged(nameof(AssignedRolesTitle));
                    OnPropertyChanged(nameof(MemberAbilitiesTitle));
                }

                Status = assigned
                    ? $"Assigned {member.Name} to {row.Role.Name}."
                    : $"Removed {member.Name} from {row.Role.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                row.SetCheckedWithoutChange(!assigned);
                OnPropertyChanged(nameof(RoleAssignmentsStatus));
                ReportError(exception);
            }
        }

        private void RecomputeMemberAbilities(GroupMemberRow member)
        {
            MemberAbilities.Clear();
            ulong powers;
            if (_roleMembersLoaded)
            {
                powers = 0;
                foreach (var role in Roles)
                {
                    if (role.IsEveryoneRole || _roleMembers.Contains(new GroupRoleMember(role.Id, member.AgentId)))
                    {
                        powers |= role.Role.Powers;
                    }
                }
            }
            else
            {
                powers = member.Powers;
            }

            foreach (var ability in GroupPowerCatalog.Describe(powers))
            {
                MemberAbilities.Add(new GroupAbilityRow(ability));
            }

            OnPropertyChanged(nameof(MemberAbilitiesStatus));
            OnPropertyChanged(nameof(MemberAbilitiesTitle));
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

        private void RaiseAdminCommands()
        {
            OnPropertyChanged(nameof(CanInviteMember));
            OnPropertyChanged(nameof(CanEjectMember));
            OnPropertyChanged(nameof(CanBanMember));
            OnPropertyChanged(nameof(CanModerateMember));
            EjectMemberCommand.RaiseCanExecuteChanged();
            BanMemberCommand.RaiseCanExecuteChanged();
            UnbanMemberCommand.RaiseCanExecuteChanged();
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
            OnPropertyChanged(nameof(CanEjectMember));
            OnPropertyChanged(nameof(CanBanMember));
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
