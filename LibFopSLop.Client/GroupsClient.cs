using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed class GroupsClient
    {
        private readonly SecondLifeClient _client;

        internal GroupsClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>Queues a history request. Consume GroupNoticePageEvent pages; the protocol has no final-page marker.</summary>
        public Task RequestNoticeHistoryAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().QueueGroupCommandAsync(MessageId.GroupNoticesListRequest, groupId, default, cancellationToken);
        }

        /// <summary>Queues a request for a historical notice. Consume RequestedGroupNoticeEvent.</summary>
        public Task RequestNoticeAsync(Guid noticeId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(noticeId, Guid.Empty);
            return GetConnectedSession().QueueGroupCommandAsync(MessageId.GroupNoticeRequest, noticeId, default, cancellationToken);
        }

        public Task<GroupProfile> GetProfileAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GroupAdministration.GetGroupProfileAsync(groupId, cancellationToken);
        }


        /// <summary>Sets this account's own weekly contribution for one group (SetGroupContribution).</summary>
        public Task SetContributionAsync(Guid groupId, int contribution, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().SetGroupContributionAsync(groupId, contribution, cancellationToken);
        }

        /// <summary>Sets this account's notice subscription and list-in-profile flag (SetGroupAcceptNotices).</summary>
        public Task SetAcceptNoticesAsync(Guid groupId, bool acceptNotices, bool listInProfile, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().SetGroupAcceptNoticesAsync(groupId, acceptNotices, listInProfile, cancellationToken);
        }
        public Task<IReadOnlyList<GroupRoleMember>> GetRoleMembersAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GroupAdministration.GetGroupRoleMembersAsync(groupId, cancellationToken);
        }

        /// <summary>Waits for the simulator's eject result. A fresh roster can independently verify the member is gone.</summary>
        public Task EjectMemberAsync(Guid groupId, Guid agentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().GroupAdministration.EjectGroupMemberAsync(groupId, agentId, cancellationToken);
        }

        /// <summary>Queues title selection. Read group titles to verify the selected role.</summary>
        public Task SelectTitleAsync(Guid groupId, Guid roleId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GroupAdministration.SelectGroupTitleAsync(groupId, roleId, cancellationToken);
        }

        /// <summary>Queues a role assignment or removal. Read group role members to verify it.</summary>
        public Task SetRoleMembershipAsync(Guid groupId, Guid roleId, Guid agentId, bool add, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(roleId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().GroupAdministration.SetGroupRoleMembershipAsync(groupId, roleId, agentId, add, cancellationToken);
        }

        /// <summary>Creates a uniquely named role and returns its server-assigned identity. Refetch roles before retrying an ambiguous result.</summary>
        public async Task<SimGroupRole> CreateRoleAsync(Guid groupId, string name, string description, string title, ulong powers, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ValidateGroupString(name, 20, nameof(name));
            ValidateGroupString(description, 254, nameof(description));
            ValidateGroupString(title, 20, nameof(title));
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            var session = GetConnectedSession();
            var existing = await session.GetGroupRolesAsync(groupId, cancellationToken).ConfigureAwait(false);
            if (existing.Any(role => string.Equals(role.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new GroupException("GroupRoleNameAlreadyExists");
            }

            await session.GroupAdministration.WriteGroupRoleAsync(groupId, Guid.NewGuid(), name, description, title, powers, 4, cancellationToken).ConfigureAwait(false);
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var roles = await session.GetGroupRolesAsync(groupId, cancellationToken).ConfigureAwait(false);
                var matches = roles.Where(role => role.Id != Guid.Empty && role.Name == name && existing.All(old => old.Id != role.Id)).ToArray();
                if (matches.Length > 1)
                {
                    throw new GroupException("AmbiguousGroupRoleCreation");
                }

                if (matches.Length == 1 && matches[0].Description == description && matches[0].Title == title && matches[0].Powers == powers)
                {
                    return matches[0];
                }

                if (attempt < 4)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                }
            }

            throw new GroupException("GroupRoleCreationUnconfirmed");
        }

        /// <summary>GroupRoleUpdate Change values from llgroupmgr.cpp.</summary>
        public enum GroupRoleUpdateKind : byte
        {
            Data = 1,
            Powers = 2,
            DataAndPowers = 3,
        }

        /// <summary>Queues replacement of a role's text and powers. Read group roles to verify the update.</summary>
        public Task UpdateRoleAsync(Guid groupId, Guid roleId, string name, string description, string title, ulong powers, CancellationToken cancellationToken = default)
        {
            return WriteGroupRoleAsync(groupId, roleId, name, description, title, powers, (byte)GroupRoleUpdateKind.DataAndPowers, cancellationToken);
        }

        /// <summary>Queues a partial GroupRoleUpdate: header/name/title/powers or powers only.</summary>
        public Task UpdateRoleAsync(Guid groupId, Guid roleId, string name, string description, string title, ulong powers, GroupRoleUpdateKind kind, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(kind, (GroupRoleUpdateKind)0);
            return WriteGroupRoleAsync(groupId, roleId, name, description, title, powers, (byte)kind, cancellationToken);
        }

        /// <summary>Changes only the powers of a role, including the Everyone role's null id.</summary>
        public Task UpdateRolePowersAsync(Guid groupId, Guid roleId, ulong powers, CancellationToken cancellationToken = default)
        {
            return WriteGroupRoleAsync(groupId, roleId, string.Empty, string.Empty, string.Empty, powers, (byte)GroupRoleUpdateKind.Powers, cancellationToken);
        }

        /// <summary>Queues deletion of a custom role. Read group roles to verify removal.</summary>
        public Task DeleteRoleAsync(Guid groupId, Guid roleId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(roleId, Guid.Empty);
            return WriteGroupRoleAsync(groupId, roleId, string.Empty, string.Empty, string.Empty, 0, 5, cancellationToken);
        }

        /// <summary>Queues replacement of the group's settings. Read the group profile to verify the update.</summary>
        public Task UpdateSettingsAsync(Guid groupId, GroupSettings settings, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentOutOfRangeException.ThrowIfNegative(settings.EnrollmentFee);
            ValidateGroupString(settings.Charter, 1023, nameof(settings));
            return GetConnectedSession().GroupAdministration.UpdateGroupSettingsAsync(groupId, settings, cancellationToken);
        }

        private Task WriteGroupRoleAsync(Guid groupId, Guid roleId, string name, string description, string title, ulong powers, byte change, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            if (change != 5 && change != (byte)GroupRoleUpdateKind.Powers)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
            }

            ValidateGroupString(name, 20, nameof(name));
            ValidateGroupString(description, 254, nameof(description));
            ValidateGroupString(title, 20, nameof(title));
            return GetConnectedSession().GroupAdministration.WriteGroupRoleAsync(groupId, roleId, name, description, title, powers, change, token);
        }

        private static void ValidateGroupString(string value, int maxBytes, string paramName)
        {
            ArgumentNullException.ThrowIfNull(value, paramName);
            if (value.Contains('\0') || Encoding.UTF8.GetByteCount(value) > maxBytes)
            {
                throw new ArgumentException("The group field exceeds its UTF-8 limit or contains NUL.", paramName);
            }
        }

        public Task LeaveAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().LeaveGroupAsync(groupId, cancellationToken);
        }

        /// <summary>
        /// Creates a group with the viewer's 4-35 printable ASCII name rule and sends CreateGroupRequest. The server charges
        /// its group-creation fee; this call performs no balance or benefit precheck, and LiveTests never invoke it.
        /// </summary>
        public Task<GroupCreationResult> CreateAsync(
            string name,
            string charter = "",
            bool showInList = true,
            Guid? insigniaId = null,
            int membershipFee = 0,
            bool openEnrollment = false,
            bool allowPublish = false,
            bool maturePublish = false,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(charter);
            return GetConnectedSession().CreateGroupAsync(name, charter, showInList, insigniaId ?? Guid.Empty, membershipFee, openEnrollment, allowPublish, maturePublish, cancellationToken);
        }

        /// <summary>
        /// Sends JoinGroupRequest and waits for JoinGroupReply. Membership and fee policy are enforced by the service; this
        /// call performs no local balance or benefit precheck, and LiveTests never invoke it.
        /// </summary>
        public Task<GroupJoinResult> JoinAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().JoinGroupAsync(groupId, 0, cancellationToken);
        }

        /// <summary>
        /// Joins a group with the viewer's prechecks when the caller knows the group's enrollment fee: the login membership
        /// cap and the last observed balance are checked before JoinGroupRequest is sent.
        /// </summary>
        public Task<GroupJoinResult> JoinAsync(Guid groupId, int membershipFee, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(membershipFee);
            return GetConnectedSession().JoinGroupAsync(groupId, membershipFee, cancellationToken);
        }

        public Task<IReadOnlyList<Guid>> GetBansAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupBansAsync(groupId, cancellationToken);
        }

        /// <summary>Reads ban entries with their ban dates; entries without a date keep a null BanDate.</summary>
        public Task<IReadOnlyList<GroupBan>> GetBanListAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupBanListAsync(groupId, cancellationToken);
        }

        public Task SetBanAsync(Guid groupId, Guid agentId, bool banned, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().SetGroupBanAsync(groupId, agentId, banned, cancellationToken);
        }

        /// <summary>
        /// Applies a ban change and returns the service's ban list. Pass <paramref name="refresh"/> to mirror the viewer's
        /// BAN_UPDATE follow-up GET.
        /// </summary>
        public Task<IReadOnlyList<GroupBan>> SetBanAndReadAsync(Guid groupId, Guid agentId, bool banned, bool refresh = false, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().SetGroupBanAndReadAsync(groupId, agentId, banned, refresh, cancellationToken);
        }

        public Task SendNoticeAsync(Guid groupId, string subject, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(subject);
            ArgumentNullException.ThrowIfNull(text);
            if (subject.Contains('|') || subject.Contains('\0') || text.Contains('\0') || Encoding.UTF8.GetByteCount(subject) + Encoding.UTF8.GetByteCount(text) + 1 > SimMessages.MaxChatUtf8Bytes)
            {
                throw new ArgumentException("Use a subject without a pipe and a notice that fits in the text field without NULs.");
            }

            return GetConnectedSession().SendGroupNoticeAsync(groupId, $"{subject}|{text}", cancellationToken);
        }

        /// <summary>Sends a group notice with an owned personal inventory item attachment, using the viewer's LLSD bucket.</summary>
        public Task SendNoticeAsync(Guid groupId, string subject, string text, Guid attachmentItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(attachmentItemId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(subject);
            ArgumentNullException.ThrowIfNull(text);
            if (subject.Contains('|') || subject.Contains('\0') || text.Contains('\0')
                || Encoding.UTF8.GetByteCount(subject) + Encoding.UTF8.GetByteCount(text) + 1 > SimMessages.MaxChatUtf8Bytes)
            {
                throw new ArgumentException("Use a subject without a pipe and a notice that fits in the text field without NULs.");
            }

            return GetConnectedSession().SendGroupNoticeAsync(groupId, $"{subject}|{text}", attachmentItemId, cancellationToken);
        }

        public Task InviteAsync(Guid groupId, Guid invitee, Guid roleId = default, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(invitee, Guid.Empty);
            return GetConnectedSession().InviteToGroupAsync(groupId, invitee, roleId, cancellationToken);
        }

        /// <summary>
        /// Queues a response to a pending invitation. Pass <see cref="GroupInvitationEvent.PendingId"/>; offline
        /// invitations (null session id) are answered through the AcceptGroupInvite/DeclineGroupInvite capability and
        /// then refreshed with AgentDataUpdateRequest.
        /// </summary>
        /// <param name="agreedFee">What the user agreed to pay. Accepting an invitation that costs L$ fails unless it is the same.</param>
        public Task RespondToInvitationAsync(Guid pendingId, bool accept, int agreedFee = 0, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(pendingId, Guid.Empty);
            return GetConnectedSession().RespondToGroupInvitationAsync(pendingId, accept, agreedFee, cancellationToken);
        }

        /// <summary>
        /// Answers an invitation, also one from an earlier session that the caller kept: the official viewer answers from what
        /// it saved with the notification (llviewermessage.cpp:584-670).
        /// </summary>
        public Task RespondToInvitationAsync(GroupInvitationEvent invitation, bool accept, int agreedFee = 0, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(invitation);
            ArgumentOutOfRangeException.ThrowIfEqual(invitation.GroupId, Guid.Empty, nameof(invitation));
            return GetConnectedSession().RespondToGroupInvitationAsync(invitation, accept, agreedFee, cancellationToken);
        }

        /// <summary>
        /// Answers an invitation that arrived offline through the AcceptGroupInvite or DeclineGroupInvite capability.
        /// Online invitations are answered with <see cref="RespondToInvitationAsync"/>.
        /// </summary>
        public Task RespondToOfflineInvitationAsync(Guid groupId, bool accept, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().RespondToOfflineGroupInviteAsync(groupId, accept, cancellationToken);
        }
        public Task StartChatAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().StartGroupChatAsync(groupId, cancellationToken);
        }

        /// <summary>The session id of an open group chat, or null when that group's chat has not started.</summary>
        public Guid? GetChatSessionId(Guid groupId)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            var session = GetConnectedSession().GetGroupChatSessionId(groupId);
            return session == Guid.Empty ? null : session;
        }

        public Task SendChatAsync(Guid groupId, string text, CancellationToken cancellationToken = default)
        {
            if (!GetConnectedSession().IsGroupChatOpen(groupId))
            {
                throw new GroupException("GroupChatNotOpen");
            }

            _client.Rlv.DemandSendGroupChat(groupId, text);
            return _client.Chat.QueueChat(text, NearbyChatKind.Normal, groupId, true, cancellationToken);
        }

        /// <summary>Leaves the open group-chat session and clears its local participant state.</summary>
        public Task LeaveChatAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().LeaveGroupChatAsync(groupId, cancellationToken);
        }

        public Task<IReadOnlyList<GroupMember>> GetMembersAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupMembersAsync(groupId, cancellationToken);
        }

        /// <summary>
        /// Reads a roster page with the viewer's sort selector. The accepted column names are name, donated, online and
        /// title; any other value sends no sort_column, matching the viewer's warning-and-continue behavior.
        /// </summary>
        public Task<IReadOnlyList<GroupMember>> GetMembersAsync(Guid groupId, string? sortColumn, bool sortDescending, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupMembersAsync(groupId, sortColumn, sortDescending, cancellationToken);
        }

        /// <summary>
        /// Reads group members through the legacy GroupMembersRequest fallback, including contribution, powers,
        /// online status and title. The viewer uses this path when the region lacks the GroupMemberData capability.
        /// </summary>
        public Task<IReadOnlyList<SimGroupMember>> GetMembersLegacyAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupMembersLegacyAsync(groupId, cancellationToken);
        }

        public Task<IReadOnlyList<SimGroupRole>> GetRolesAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupRolesAsync(groupId, cancellationToken);
        }

        public Task<IReadOnlyList<SimGroupTitle>> GetTitlesAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupTitlesAsync(groupId, cancellationToken);
        }

        /// <summary>The active group, title, powers and name last applied from AgentDataUpdate; null when none is active.</summary>
        public ActiveGroupEvent? ActiveGroup => GetConnectedSession().ActiveGroup;

        /// <summary>Rows last applied from the AgentGroupDataUpdate event queue; AgentDropGroup removes them.</summary>
        public IReadOnlyList<GroupMembershipEvent> Memberships => GetConnectedSession().GroupMemberships;

        /// <summary>The login benefit's group-creation fee, or null when the benefit omitted it.</summary>
        public int? CreateGroupCost => _client.Uploads.Benefits?.CreateGroupCost;

        /// <summary>The login benefit's group membership cap, or null when the benefit omitted it.</summary>
        public int? MembershipLimit => _client.Uploads.Benefits?.GroupMembershipLimit;

        public Task RequestActiveAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().QueueGroupCommandAsync(MessageId.AgentDataUpdateRequest, default, default, cancellationToken);
        }

        public Task ActivateAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            _client.Rlv.DemandSetGroup();
            return GetConnectedSession().QueueGroupCommandAsync(MessageId.ActivateGroup, groupId, default, cancellationToken);
        }

        /// <summary>Reads the group's money summary for the viewer's interval days (0, 1, 7 or 30) and period.</summary>
        public Task<GroupAccountSummary> GetAccountSummaryAsync(Guid groupId, int intervalDays = 7, int currentInterval = 0, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupAccountSummaryAsync(groupId, intervalDays, currentInterval, cancellationToken);
        }

        /// <summary>Reads the group's money detail rows and requires the reply to echo the requested interval.</summary>
        public Task<GroupAccountDetails> GetAccountDetailsAsync(Guid groupId, int intervalDays = 7, int currentInterval = 0, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupAccountDetailsAsync(groupId, intervalDays, currentInterval, cancellationToken);
        }

        /// <summary>Reads the group's money transaction rows for the requested interval.</summary>
        public Task<GroupAccountTransactions> GetAccountTransactionsAsync(Guid groupId, int intervalDays = 7, int currentInterval = 0, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupAccountTransactionsAsync(groupId, intervalDays, currentInterval, cancellationToken);
        }
    }
}
