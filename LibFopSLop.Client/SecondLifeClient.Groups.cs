namespace LibFopSLop.Client
{
    public sealed record GroupInvitationEvent(Guid GroupId, Guid InvitationId, Guid RoleId, string SenderName, string Text, int Fee) : ClientEvent
    {
        /// <summary>The ID to pass to RespondToInvitationAsync; equals InvitationId online and GroupId for an offline invite.</summary>
        public Guid PendingId { get; init; }

        /// <summary>True when the invite came from offline storage (session id null); answer it through the capability.</summary>
        public bool IsOffline { get; init; }
    }

    public sealed record GroupMembershipEvent(Guid GroupId, string Name) : ClientEvent
    {
        public Guid InsigniaId { get; init; }
        public ulong GroupPowers { get; init; }
        public bool AcceptNotices { get; init; }
        public int Contribution { get; init; }
        public bool? ListInProfile { get; init; }
    }

    public sealed record GroupMembershipEndedEvent(Guid GroupId) : ClientEvent;

    public sealed record GroupNoticeEvent(Guid GroupId, string SenderName, string Subject, string Text, bool HasAttachment) : ClientEvent
    {
        /// <summary>Transaction id of the deferred attachment offer, or empty when none is pending.</summary>
        public Guid AttachmentTransactionId { get; init; }

        /// <summary>Asset type from the notice bucket for the deferred attachment.</summary>
        public int AttachmentAssetType { get; init; }

        /// <summary>Item name from the notice bucket for the deferred attachment.</summary>
        public string AttachmentName { get; init; } = string.Empty;
    }

    public sealed record GroupChatMessageEvent(Guid GroupId, Guid SenderId, string SenderName, string Text) : ClientEvent;

    public sealed record ActiveGroupEvent(Guid GroupId) : ClientEvent
    {
        public string GroupTitle { get; init; } = string.Empty;
        public ulong GroupPowers { get; init; }
        public string GroupName { get; init; } = string.Empty;
    }

    /// <summary>One group-ban entry; BanDate is null when the service omitted it.</summary>
    public sealed record GroupBan(Guid AgentId, DateTimeOffset? BanDate);

    /// <summary>CreateGroupReply: GroupId is the new group on success, and Message is the server's rejection text.</summary>
    public sealed record GroupCreationResult(Guid GroupId, bool Success, string Message);

    /// <summary>JoinGroupReply: Success is false when the service rejected the join.</summary>
    public sealed record GroupJoinResult(Guid GroupId, bool Success);

    public sealed record GroupMember(Guid AgentId, bool IsOwner, string Title)
    {
        /// <summary>Donated square metres from the GroupMemberData capability or the legacy Contribution field.</summary>
        public int Contribution { get; init; }

        /// <summary>Effective member powers, including defaults.default_powers when the member row omits them.</summary>
        public ulong Powers { get; init; }

        /// <summary>Raw last-login value ("Online" or a date) from the capability, or the legacy OnlineStatus string.</summary>
        public string OnlineStatus { get; init; } = string.Empty;
    }

    public sealed class GroupException(string code) : Exception(code)
    {
        public string Code { get; } = code;

        /// <summary>Server-provided error text from a rejected group-chat start, when present.</summary>
        public string? Detail { get; init; }
    }
}
