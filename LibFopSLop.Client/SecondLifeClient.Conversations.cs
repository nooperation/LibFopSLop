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

    /// <summary>
    /// The voice channel of a group, ad-hoc or p2p call: <c>voice_credentials</c> from ChatSessionRequest "call", or the
    /// <c>voice</c> block of an invitation (channel_uri, channel_credentials, voice_server_type). Feed it to
    /// ProvisionVoiceAccountRequest as channel_type "multiagent".
    /// </summary>
    public sealed record VoiceCallChannel(string ChannelUri, string Credentials, string VoiceServerType)
    {
        internal static VoiceCallChannel? From(LlsdXml.Value? value)
        {
            if (value is not LlsdXml.Map map)
            {
                return null;
            }

            static string Text(LlsdXml.Map map, string key) => map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<string> text => text.Data,
                LlsdXml.Scalar<Guid> id => id.Data.ToString(),
                _ => string.Empty,
            };

            var uri = Text(map, "channel_uri");
            var type = Text(map, "voice_server_type");
            return uri.Length == 0 ? null : new VoiceCallChannel(uri, Text(map, "channel_credentials"), type.Length == 0 ? "webrtc" : type);
        }
    }

    /// <summary>
    /// A voice call invitation (ChatterBoxInvitation with a <c>voice</c> block, llimview.cpp:4441-4458): p2p when
    /// <c>invitation_type</c> is 2 (P2P_CHAT_SESSION). <see cref="Channel"/> is the invitation's channel info, null when
    /// it carries none (then ask with ChatSessionRequest "call").
    /// </summary>
    public sealed record VoiceCallInvitationEvent(Guid SessionId, string SessionName, Guid CallerId, string CallerName, bool P2P, VoiceCallChannel? Channel) : ClientEvent
    {
        /// <summary>True when the library already declined it because the caller's voice is muted (shown for logs only).</summary>
        public bool AutoDeclined { get; init; }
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
    public sealed record SystemInstantMessageEvent(Guid SenderId, string SenderName, string Text, InstantDialog Dialog, bool IsGodBroadcast) : ClientEvent;

    /// <summary>MessageBox, ConsoleAndChatHistory and GotoUrl dialogs; Url is set for GotoUrl only.</summary>
    public sealed record InstantMessageNoticeEvent(Guid SenderId, string SenderName, Guid TransactionId, InstantDialog Dialog, string Text, string Url) : ClientEvent;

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
