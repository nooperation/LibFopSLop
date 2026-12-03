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
        public GroupMemberRow(string name, string title, bool isOwner)
        {
            Name = name;
            Title = title;
            IsOwner = isOwner;
        }

        public string Name { get; }
        public string Title { get; }
        public bool IsOwner { get; }
        public string DisplayName => IsOwner ? $"{Name} (owner)" : Name;
        public string AccessibleName => $"{Name}{(IsOwner ? ", owner" : string.Empty)}{(Title.Length > 0 ? $", title {Title}" : string.Empty)}";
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
        private string _noticeDetailTitle = string.Empty;
        private string _noticeDetail = string.Empty;
        private string _noticeSubject = string.Empty;
        private string _noticeBody = string.Empty;
        private bool _isMember;
        private bool _openEnrollment;
        private int _enrollmentFee;
        private Bitmap? _groupImage;
        private Guid _groupImageId;
        private string _groupImageStatus = string.Empty;

        public GroupWindowViewModel(MainViewModel owner, Guid groupId, string groupName)
        {
            _owner = owner;
            GroupId = groupId;
            GroupName = groupName;
            RefreshCommand = new AsyncRelayCommand(LoadInfoAsync, () => !IsBusy, ReportError);
            LoadMembersCommand = new AsyncRelayCommand(LoadMembersAsync, () => !IsBusy, ReportError);
            RequestNoticesCommand = new AsyncRelayCommand(RequestNoticesAsync, () => !IsBusy, ReportError);
            OpenChatCommand = new AsyncRelayCommand(() => _owner.OpenGroupChatByIdAsync(GroupId, GroupName));
            ActivateCommand = new AsyncRelayCommand(() => _owner.ActivateGroupByIdAsync(GroupId, GroupName), () => IsMember);
            LeaveCommand = new AsyncRelayCommand(() => _owner.LeaveGroupByIdAsync(GroupId, GroupName), () => IsMember);
            JoinCommand = new AsyncRelayCommand(JoinAsync, () => IsMember == false && _openEnrollment, ReportError);
            SendNoticeCommand = new AsyncRelayCommand(SendNoticeAsync, () => IsMember && NoticeSubject.Trim().Length > 0, ReportError);
            _owner.GroupNoticesUpdated += OnGroupNoticesUpdated;
            _owner.GroupNoticeDetailReceived += OnGroupNoticeDetailReceived;
        }

        public Guid GroupId { get; }
        public string GroupName { get; }
        public string WindowTitle => $"Group — {GroupName}";

        public ObservableCollection<GroupMemberRow> Members { get; } = [];
        public ObservableCollection<GroupNoticeRow> Notices { get; } = [];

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
                    RequestNoticesCommand.RaiseCanExecuteChanged();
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
                }
            }
        }

        public GroupNoticeRow? SelectedNotice
        {
            get => _selectedNotice;
            set
            {
                if (SetProperty(ref _selectedNotice, value) && value is not null)
                {
                    _ = RequestNoticeDetailAsync(value);
                }
            }
        }

        public string NoticeDetailTitle
        {
            get => _noticeDetailTitle;
            private set => SetProperty(ref _noticeDetailTitle, value);
        }

        public string NoticeDetail
        {
            get => _noticeDetail;
            private set => SetProperty(ref _noticeDetail, value);
        }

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
        public AsyncRelayCommand RequestNoticesCommand { get; }
        public AsyncRelayCommand OpenChatCommand { get; }
        public AsyncRelayCommand ActivateCommand { get; }
        public AsyncRelayCommand LeaveCommand { get; }
        public AsyncRelayCommand JoinCommand { get; }
        public AsyncRelayCommand SendNoticeCommand { get; }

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
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var profile = await client.Groups.GetProfileAsync(GroupId, timeout.Token).ConfigureAwait(true);
                Charter = string.IsNullOrWhiteSpace(profile.Settings.Charter) ? "No charter is shown." : profile.Settings.Charter;
                MemberCount = $"{profile.MemberCount:N0} members";
                RoleCount = $"{profile.RoleCount:N0} roles";
                Balance = $"Group balance L${profile.Balance:N0}";
                IsMember = profile.Powers != 0 || client.Groups.Memberships.Any(membership => membership.GroupId == GroupId);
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
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Loading group members…";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                var members = await client.Groups.GetMembersAsync(GroupId, timeout.Token).ConfigureAwait(true);
                var subset = members.Take(500).ToArray();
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
                var rows = subset
                    .Select(member =>
                    {
                        var legacy = names.GetValueOrDefault(member.AgentId, member.AgentId.ToString());
                        var display = displayNames.GetValueOrDefault(member.AgentId);
                        var shown = _owner.FormatResidentName(legacy, display?.Username, display?.DisplayName);
                        return new GroupMemberRow(shown, member.Title, member.IsOwner);
                    })
                    .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase);
                foreach (var row in rows)
                {
                    Members.Add(row);
                }

                Status = $"Loaded {Members.Count} members{(members.Count > 500 ? " (showing the first 500)" : string.Empty)}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Group members could not be loaded.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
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
            if (notice.GroupId != GroupId)
            {
                return;
            }

            NoticeDetailTitle = $"{notice.Subject} — from {notice.SenderName}";
            NoticeDetail = notice.Text + (notice.HasAttachment ? "\n\nThis notice has an attachment; an inventory offer may arrive separately." : string.Empty);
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
