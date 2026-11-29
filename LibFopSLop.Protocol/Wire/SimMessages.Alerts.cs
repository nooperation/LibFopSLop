namespace LibFopSLop.Protocol.Wire
{
    internal sealed record SimAlertInfo(string Name, string ExtraParameters);
    internal sealed record SimAlert(string Message, bool Modal, bool AgentOnly, IReadOnlyList<SimAlertInfo> Information);
    internal sealed record SimKickUser(uint TargetIp, ushort TargetPort, Guid AgentId, Guid SessionId, string Reason);

    public static partial class SimMessages
    {
        internal static bool TryReadKickUser(ReadOnlySpan<byte> body, out SimKickUser kick)
        {
            kick = null!;
            var reader = new FieldReader(body);
            if (reader.TryUInt32(out var targetIp) == false
                || reader.TryUInt16(out var targetPort) == false
                || reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var sessionId) == false
                || reader.TryString16(out var reason) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            kick = new SimKickUser(targetIp, targetPort, agentId, sessionId, reason);
            return true;
        }

        internal static bool TryReadAlert(Packet packet, Guid agent, out SimAlert alert)
        {
            alert = null!;
            var reader = new FieldReader(packet.Body);
            var agentOnly = packet.Message == MessageId.AgentAlertMessage;
            var modal = false;
            if (agentOnly == true && (reader.TryGuid(out var recipient) == false || recipient != agent || reader.TryBool(out modal) == false))
            {
                return false;
            }
            if (reader.TryString8(out var text) == false)
            {
                return false;
            }

            var information = new List<SimAlertInfo>();
            if (agentOnly == false && reader.AtEnd == false)
            {
                if (reader.TryBlockCount(out var infoCount) == false)
                {
                    return false;
                }

                for (var index = 0; index < infoCount; index++)
                {
                    if (reader.TryString8(out var name) == false || reader.TryString8(out var parameters) == false)
                    {
                        return false;
                    }

                    information.Add(new SimAlertInfo(name, parameters));
                }

                if (reader.AtEnd == false)
                {
                    if (reader.TryBlockCount(out var agentCount) == false)
                    {
                        return false;
                    }

                    var addressedToAgent = agentCount == 0;
                    for (var index = 0; index < agentCount; index++)
                    {
                        if (reader.TryGuid(out var targetAgent) == false)
                        {
                            return false;
                        }

                        addressedToAgent |= targetAgent == agent;
                    }
                    if (addressedToAgent == false)
                    {
                        return false;
                    }
                }
            }
            if (reader.AtEnd == false)
            {
                return false;
            }

            alert = new SimAlert(text, modal, agentOnly, information.AsReadOnly());
            return true;
        }
    }
}
