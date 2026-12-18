namespace LibFopSLop.Client
{
    /// <summary>
    /// One AlertInfo notification id with its ExtraParams as text and, decoded from the LLSD map the simulator sends,
    /// its scalar parameters (for example RegionRestartMinutes: <c>NAME</c>, <c>MINUTES</c>).
    /// </summary>
    public sealed record SimulatorAlertInfo(string Name, string ExtraParameters)
    {
        public IReadOnlyDictionary<string, string> Parameters { get; init; } = new Dictionary<string, string>(0);
    }
    public sealed record SimulatorAlertEvent(string Message, bool Modal, bool AgentOnly, IReadOnlyList<SimulatorAlertInfo> Information) : ClientEvent;

    /// <summary>The simulator ended this session (KickUser); the session starts an orderly logout.</summary>
    public sealed record SimulatorKickEvent(string Reason) : ClientEvent;

    /// <summary>The legacy AssetUploadComplete result for a TransactionID/UUID upload.</summary>
    public sealed record AssetUploadCompletedEvent(Guid AssetId, sbyte AssetType, bool Success) : ClientEvent;

    /// <summary>The generic Error packet the viewer logs with its code, token, transaction id, system path and message.</summary>
    public sealed record SimulatorErrorEvent(int Code, string Token, Guid Id, string System, string Message, byte[] Data) : ClientEvent;
}
