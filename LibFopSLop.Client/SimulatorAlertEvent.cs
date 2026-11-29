namespace LibFopSLop.Client
{
    public sealed record SimulatorAlertInfo(string Name, string ExtraParameters);
    public sealed record SimulatorAlertEvent(string Message, bool Modal, bool AgentOnly, IReadOnlyList<SimulatorAlertInfo> Information) : ClientEvent;

    /// <summary>The simulator ended this session (KickUser); the session starts an orderly logout.</summary>
    public sealed record SimulatorKickEvent(string Reason) : ClientEvent;
}
