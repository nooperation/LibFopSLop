using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record GroupInvitationEvent(Guid GroupId, Guid InvitationId, Guid RoleId, string SenderName, string Text, int Fee) : ClientEvent;

    public sealed record GroupMembershipEvent(Guid GroupId, string Name) : ClientEvent
    {
        public Guid InsigniaId { get; init; }
        public ulong GroupPowers { get; init; }
        public bool AcceptNotices { get; init; }
        public int Contribution { get; init; }
        public bool? ListInProfile { get; init; }
    }

    public sealed record GroupMembershipEndedEvent(Guid GroupId) : ClientEvent;

    public sealed record GroupNoticeEvent(Guid GroupId, string SenderName, string Subject, string Text, bool HasAttachment) : ClientEvent;

    public sealed record GroupChatMessageEvent(Guid GroupId, Guid SenderId, string SenderName, string Text) : ClientEvent;

    public sealed record ActiveGroupEvent(Guid GroupId) : ClientEvent
    {
        public string GroupTitle { get; init; } = string.Empty;
        public ulong GroupPowers { get; init; }
        public string GroupName { get; init; } = string.Empty;
    }

    public sealed record GroupMember(Guid AgentId, bool IsOwner, string Title);

    public sealed class GroupException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }
}
