namespace LibFopSLop.Client
{
    public sealed record InstantMessageReceivedEvent(Guid SenderId, string SenderName, string Text) : ClientEvent
    {
        public bool IsOffline { get; init; }
        public DateTimeOffset? SentAt { get; init; }
    }

    public sealed record ConferenceInvitationEvent(Guid ConferenceId, Guid SenderId, string SenderName, string? InitialText) : ClientEvent;

    public sealed record ConferenceMessageReceivedEvent(Guid ConferenceId, Guid SenderId, string SenderName, string Text) : ClientEvent;

    public sealed record InstantMessageTypingEvent(Guid SenderId, string SenderName, bool IsTyping) : ClientEvent;

    public sealed record ObjectInstantMessageEvent(Guid? ObjectId, Guid OwnerId, bool IsGroupOwned, string ObjectName, string Text, bool IsAlert) : ClientEvent;

    public sealed record DoNotDisturbMessageEvent(Guid SenderId, string SenderName, string Text) : ClientEvent;

    public enum TeleportMessageKind { Offer, Request, Declined, Accepted }

    public sealed record TeleportMessageEvent(Guid SenderId, string SenderName, Guid TransactionId, TeleportMessageKind Kind, string Text) : ClientEvent;

    public sealed class ConferenceException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }
}
