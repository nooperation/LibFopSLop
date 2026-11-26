using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record GroupNoticePageEvent(Guid GroupId, IReadOnlyList<GroupNoticeSummary> Notices) : ClientEvent;

    public sealed record RequestedGroupNoticeEvent(GroupNoticeEvent Notice) : ClientEvent;

    public sealed partial class SecondLifeClient
    {
        /// <summary>Queues a history request. Consume GroupNoticePageEvent pages; the protocol has no final-page marker.</summary>
        public Task RequestGroupNoticeHistoryAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().QueueGroupCommandAsync(MessageId.GroupNoticesListRequest, groupId, default, cancellationToken);
        }

        /// <summary>Queues a request for a historical notice. Consume RequestedGroupNoticeEvent.</summary>
        public Task RequestGroupNoticeAsync(Guid noticeId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(noticeId, Guid.Empty);
            return GetConnectedSession().QueueGroupCommandAsync(MessageId.GroupNoticeRequest, noticeId, default, cancellationToken);
        }

        public Task<GroupProfile> GetGroupProfileAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupProfileAsync(groupId, cancellationToken);
        }

        public Task<IReadOnlyList<GroupRoleMember>> GetGroupRoleMembersAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupRoleMembersAsync(groupId, cancellationToken);
        }

        /// <summary>Waits for the simulator's eject result. A fresh roster can independently verify the member is gone.</summary>
        public Task EjectGroupMemberAsync(Guid groupId, Guid agentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().EjectGroupMemberAsync(groupId, agentId, cancellationToken);
        }

        /// <summary>Queues title selection. Read group titles to verify the selected role.</summary>
        public Task SelectGroupTitleAsync(Guid groupId, Guid roleId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().SelectGroupTitleAsync(groupId, roleId, cancellationToken);
        }

        /// <summary>Queues a role assignment or removal. Read group role members to verify it.</summary>
        public Task SetGroupRoleMembershipAsync(Guid groupId, Guid roleId, Guid agentId, bool add, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(roleId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().SetGroupRoleMembershipAsync(groupId, roleId, agentId, add, cancellationToken);
        }

        /// <summary>Creates a uniquely named role and returns its server-assigned identity. Refetch roles before retrying an ambiguous result.</summary>
        public async Task<SimGroupRole> CreateGroupRoleAsync(Guid groupId, string name, string description, string title, ulong powers, CancellationToken cancellationToken = default)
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

            await session.WriteGroupRoleAsync(groupId, Guid.NewGuid(), name, description, title, powers, 4, cancellationToken).ConfigureAwait(false);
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

        /// <summary>Queues replacement of a role's text and powers. Read group roles to verify the update.</summary>
        public Task UpdateGroupRoleAsync(Guid groupId, Guid roleId, string name, string description, string title, ulong powers, CancellationToken cancellationToken = default) =>
            WriteGroupRoleAsync(groupId, roleId, name, description, title, powers, 3, cancellationToken);

        /// <summary>Queues deletion of a custom role. Read group roles to verify removal.</summary>
        public Task DeleteGroupRoleAsync(Guid groupId, Guid roleId, CancellationToken cancellationToken = default) =>
            WriteGroupRoleAsync(groupId, roleId, string.Empty, string.Empty, string.Empty, 0, 5, cancellationToken);

        /// <summary>Queues replacement of the group's settings. Read the group profile to verify the update.</summary>
        public Task UpdateGroupSettingsAsync(Guid groupId, GroupSettings settings, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentOutOfRangeException.ThrowIfNegative(settings.EnrollmentFee);
            ValidateGroupString(settings.Charter, 1023, nameof(settings));
            return GetConnectedSession().UpdateGroupSettingsAsync(groupId, settings, cancellationToken);
        }

        private Task WriteGroupRoleAsync(Guid groupId, Guid roleId, string name, string description, string title, ulong powers, byte change, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(roleId, Guid.Empty);
            if (change != 5)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
            }

            ValidateGroupString(name, 20, nameof(name));
            ValidateGroupString(description, 254, nameof(description));
            ValidateGroupString(title, 20, nameof(title));
            return GetConnectedSession().WriteGroupRoleAsync(groupId, roleId, name, description, title, powers, change, token);
        }

        private static void ValidateGroupString(string value, int maxBytes, string paramName)
        {
            ArgumentNullException.ThrowIfNull(value, paramName);
            if (value.Contains('\0') || Encoding.UTF8.GetByteCount(value) > maxBytes)
            {
                throw new ArgumentException("The group field exceeds its UTF-8 limit or contains NUL.", paramName);
            }
        }
    }
}
