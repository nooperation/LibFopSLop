using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record GroupInvitationEvent(Guid GroupId, Guid InvitationId, Guid RoleId, string SenderName, string Text, int Fee) : ClientEvent;

    public sealed record GroupMembershipEvent(Guid GroupId, string Name) : ClientEvent;

    public sealed record GroupMembershipEndedEvent(Guid GroupId) : ClientEvent;

    public sealed record GroupNoticeEvent(Guid GroupId, string SenderName, string Subject, string Text, bool HasAttachment) : ClientEvent;

    public sealed record GroupChatMessageEvent(Guid GroupId, Guid SenderId, string SenderName, string Text) : ClientEvent;

    public sealed record ActiveGroupEvent(Guid GroupId) : ClientEvent;

    public sealed record GroupMember(Guid AgentId, bool IsOwner, string Title);

    public sealed class GroupException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }

    public sealed partial class SecondLifeClient
    {
        public Task LeaveGroupAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().LeaveGroupAsync(groupId, cancellationToken);
        }

        public Task<IReadOnlyList<Guid>> GetGroupBansAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupBansAsync(groupId, cancellationToken);
        }

        public Task SetGroupBanAsync(Guid groupId, Guid agentId, bool banned, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().SetGroupBanAsync(groupId, agentId, banned, cancellationToken);
        }

        public Task SendGroupNoticeAsync(Guid groupId, string subject, string text, CancellationToken cancellationToken = default)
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

        public Task InviteToGroupAsync(Guid groupId, Guid invitee, Guid roleId = default, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(invitee, Guid.Empty);
            return GetConnectedSession().InviteToGroupAsync(groupId, invitee, roleId, cancellationToken);
        }

        /// <summary>Queues a response to a pending invitation. Acceptance of paid invitations is not supported.</summary>
        public Task RespondToGroupInvitationAsync(Guid invitationId, bool accept, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(invitationId, Guid.Empty);
            return GetConnectedSession().RespondToGroupInvitationAsync(invitationId, accept, cancellationToken);
        }

        public Task StartGroupChatAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().StartGroupChatAsync(groupId, cancellationToken);
        }

        public Task SendGroupChatAsync(Guid groupId, string text, CancellationToken cancellationToken = default)
        {
            if (!GetConnectedSession().IsGroupChatOpen(groupId))
            {
                throw new GroupException("GroupChatNotOpen");
            }

            return QueueChat(text, NearbyChatKind.Normal, groupId, true, cancellationToken);
        }

        public Task<IReadOnlyList<GroupMember>> GetGroupMembersAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupMembersAsync(groupId, cancellationToken);
        }

        public Task<IReadOnlyList<SimGroupRole>> GetGroupRolesAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupRolesAsync(groupId, cancellationToken);
        }

        public Task<IReadOnlyList<SimGroupTitle>> GetGroupTitlesAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return GetConnectedSession().GetGroupTitlesAsync(groupId, cancellationToken);
        }

        public Task RequestActiveGroupAsync(CancellationToken cancellationToken = default) => GetConnectedSession().QueueGroupCommandAsync(MessageId.AgentDataUpdateRequest, default, default, cancellationToken);

        public Task ActivateGroupAsync(Guid groupId, CancellationToken cancellationToken = default) => GetConnectedSession().QueueGroupCommandAsync(MessageId.ActivateGroup, groupId, default, cancellationToken);
    }
}
