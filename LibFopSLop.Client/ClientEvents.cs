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

    public sealed record ConnectionFailureEvent(ConnectionStage Stage, string Code) : ClientEvent;

    public sealed record LogoutEvent(LogoutOutcome Outcome) : ClientEvent;

    public sealed record ChatDeliveryUnconfirmedEvent : ClientEvent;

    public sealed record NearbyChatEvent(
        string SenderName,
        Guid SourceId,
        Guid OwnerId,
        ChatSource Source,
        NearbyChatKind Kind,
        ChatAudibility Audibility,
        string Text) : ClientEvent;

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
        internal ConnectionException(ConnectionStage stage, string code)
            : base($"{stage}: {code}")
        {
            Stage = stage;
            Code = code;
        }

        public ConnectionStage Stage { get; }

        public string Code { get; }
    }
}