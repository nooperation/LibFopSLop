namespace LibFopSLop.Client
{
    public sealed record SimulatorAlertInfo(string Name, string ExtraParameters);
    public sealed record SimulatorAlertEvent(string Message, bool Modal, bool AgentOnly, IReadOnlyList<SimulatorAlertInfo> Information) : ClientEvent;
}
