namespace LibFopSLop.Client
{
    public enum ConnectionStage
    {
        Authenticating,
        LoginAccepted,
        SeedGranted,
        CircuitEstablished,
        RegionHandshakeReceived,
        RegionHandshakeAcknowledged,
        MovementRequested,
        MovementConfirmed,
        RegionEntered,
        Disconnecting,
        Closed,
    }

    public enum LogoutOutcome
    {
        NotConnected,
        PeerConfirmed,
        TimedOut,
        TransportClosed,
    }

    public abstract record ClientEvent;

    public sealed record ConnectionEvent(ConnectionStage Stage) : ClientEvent;

    public sealed record RegionEnteredEvent(string Name, ulong RegionHandle) : ClientEvent
    {
        private const ulong SkipScriptsFlag = 1UL << 13;

        public ulong Flags { get; init; }
        public bool ScriptExecutionDisabled => (Flags & SkipScriptsFlag) != 0;
    }

    public sealed record ConnectionFailureEvent(ConnectionStage Stage, string Code) : ClientEvent
    {
        public int? HttpStatus { get; init; }
        public HttpRequestError? HttpRequestError { get; init; }
        public System.Net.Sockets.SocketError? SocketError { get; init; }
        public CircuitObservations? Circuit { get; init; }
    }

    public sealed record CircuitObservations(
        long DatagramsReceived,
        bool CircuitAcknowledged,
        bool HandshakeReceived,
        bool HandshakeAcknowledged,
        bool MovementRequestAcknowledged,
        bool MovementConfirmed,
        long InvalidHandshakes,
        long InvalidMovementReplies,
        long MismatchedMovementReplies,
        long InvalidLogoutReplies)
    {
        public long MalformedDatagrams { get; init; }
        public long DuplicateDatagrams { get; init; }
        public long ExplicitAckDatagrams { get; init; }
        public long PingDatagrams { get; init; }
        public long AlertDatagrams { get; init; }
        public long OtherDatagrams { get; init; }
    }

    /// <summary>The simulator's LogoutReply; CredentialsMatched is false when the reply named another agent/session.</summary>
    public sealed record LogoutReplyReceivedEvent(Guid AgentId, Guid SessionId, bool CredentialsMatched, IReadOnlyList<Guid> ItemIds) : ClientEvent;

    public sealed record LogoutEvent(LogoutOutcome Outcome) : ClientEvent
    {
        public CircuitObservations? Circuit { get; init; }
    }

    /// <summary>
    /// The simulator did not acknowledge something sent as chat, also not after the repeats: most likely it never arrived.
    /// </summary>
    /// <param name="Text">What was said, or null for an answer or a group request that is no line of chat.</param>
    /// <param name="Target">The resident, group or conference it was for; empty for nearby chat.</param>
    public sealed record ChatDeliveryUnconfirmedEvent(
        string? Text = null,
        NearbyChatKind Kind = NearbyChatKind.Normal,
        Guid Target = default,
        bool IsConference = false,
        int Channel = 0) : ClientEvent;

    /// <summary>The simulator acknowledged these UDP sends, not their display to other viewers.</summary>
    public sealed record ChatAcknowledgedEvent(int Count) : ClientEvent;

    /// <summary>A simulator typing indicator (CHAT_TYPE_START/STOP), not a chat utterance.</summary>
    public sealed record NearbyChatTypingEvent(Guid SourceId, bool Typing) : ClientEvent;

    public sealed record NearbyChatEvent(
        string SenderName,
        Guid SourceId,
        Guid OwnerId,
        ChatSource Source,
        NearbyChatKind Kind,
        ChatAudibility Audibility,
        string Text,
        System.Numerics.Vector3 Position) : ClientEvent;

    public enum ChatSource : byte
    {
        System = 0,
        Agent = 1,
        Object = 2,
        Teleport = 3,
        Unknown = 4,
        Region = 5,
    }

    public enum NearbyChatKind : byte
    {
        Whisper = 0,
        Normal = 1,
        Shout = 2,
        Debug = 6,
        Region = 7,
        Owner = 8,
        Direct = 9,
    }

    public enum ChatAudibility : byte
    {
        NotAudible = 255,
        Barely = 0,
        Fully = 1,
    }

    public sealed class ConnectionException : Exception
    {
        /// <param name="stage">How far the connection got.</param>
        /// <param name="code">What went wrong.</param>
        /// <param name="cause">The grid's refusal, with its reason and text, when it was one.</param>
        internal ConnectionException(ConnectionStage stage, string code, LibFopSLop.Protocol.Http.GridException? cause = null)
            : base($"{stage}: {code}", cause)
        {
            Stage = stage;
            Code = code;
        }

        public ConnectionStage Stage { get; }

        public string Code { get; }
    }
}
