using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record InstantMessageReceivedEvent(Guid SenderId, string SenderName, string Text) : ClientEvent
    {
        public bool IsOffline { get; init; }
        public DateTimeOffset? SentAt { get; init; }
        /// <summary>Decoded binary-LLSD MetaData, null when absent or malformed.</summary>
        public LlsdXml.Value? Metadata { get; init; }
        /// <summary>Server-injected notice id (metadata.notice.id), if any.</summary>
        public string? NoticeId { get; init; }
        public LlsdXml.Value? NoticeData { get; init; }
    }

    public sealed record ConferenceInvitationEvent(Guid ConferenceId, Guid SenderId, string SenderName, string? InitialText) : ClientEvent
    {
        /// <summary>The instantmessage form's offline flag; the viewer prefixes the saved-message label for these.</summary>
        public bool IsOffline { get; init; }

        /// <summary>The instantmessage form's timestamp, when the server supplies a positive Unix time.</summary>
        public DateTimeOffset? SentAt { get; init; }

        /// <summary>The binary bucket's NUL-terminated text, usually the session name; empty when absent.</summary>
        public string SessionName { get; init; } = string.Empty;
    }

    public sealed record ConferenceMessageReceivedEvent(Guid ConferenceId, Guid SenderId, string SenderName, string Text) : ClientEvent;

    public sealed record InstantMessageTypingEvent(Guid SenderId, string SenderName, bool IsTyping) : ClientEvent;

    public sealed record ObjectInstantMessageEvent(Guid? ObjectId, Guid OwnerId, bool IsGroupOwned, string ObjectName, string Text, bool IsAlert) : ClientEvent
    {
        /// <summary>The object's slurl from the binary bucket, empty for older simulators.</summary>
        public string Slurl { get; init; } = string.Empty;
        public LlsdXml.Value? Metadata { get; init; }
        public string? NoticeId { get; init; }
        public LlsdXml.Value? NoticeData { get; init; }
    }

    public sealed record DoNotDisturbMessageEvent(Guid SenderId, string SenderName, string Text) : ClientEvent;

    /// <summary>A system notice (null sender) or a god broadcast (null recipient).</summary>
    public sealed record SystemInstantMessageEvent(Guid SenderId, string SenderName, string Text, InstantDialog Dialog,
        bool IsGodBroadcast) : ClientEvent;

    /// <summary>MessageBox, ConsoleAndChatHistory and GotoUrl dialogs; Url is set for GotoUrl only.</summary>
    public sealed record InstantMessageNoticeEvent(Guid SenderId, string SenderName, Guid TransactionId, InstantDialog Dialog,
        string Text, string Url) : ClientEvent;

    public enum TeleportMessageKind { Offer, Request, Declined, Accepted }

    public sealed record TeleportMessageEvent(Guid SenderId, string SenderName, Guid TransactionId, TeleportMessageKind Kind, string Text) : ClientEvent
    {
        /// <summary>The lure bucket's global region handle, zero for a request without region data.</summary>
        public ulong RegionHandle { get; init; }

        public Vector3? RegionPosition { get; init; }
        public Vector3? LookAt { get; init; }

        /// <summary>The lure region's content rating: 42 adult, 21 mature, 13 PG, 0 unspecified.</summary>
        public byte? RegionAccess { get; init; }

        /// <summary>True when the destination is reachable only after raising the preferred maturity.</summary>
        public bool RequiresMaturityIncrease { get; init; }

        /// <summary>True for IM_GODLIKE_LURE_USER, which the viewer auto-accepts and teleports to.</summary>
        public bool Godlike { get; init; }
    }

    /// <summary>Published when a lure is auto-declined because this resident's access cannot enter the region.</summary>
    public sealed record TeleportLureBlockedEvent(Guid SenderId, string SenderName, Guid TransactionId, ulong RegionHandle, byte RegionAccess) : ClientEvent;

    public sealed class ConferenceException(string code) : Exception(code)
    {
        public string Code { get; } = code;

        /// <summary>Server-provided error text from a rejected conference start, when present.</summary>
        public string? Detail { get; init; }
    }
}
