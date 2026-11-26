namespace LibFopSLop.Protocol.Wire
{
    public enum MessageId : uint
    {
        StartPingCheck = 0x01,
        CompletePingCheck = 0x02,
        AgentUpdate = 0x04,
        UseCircuitCode = 0xFFFF0003,
        ChatFromViewer = 0xFFFF0050,
        AgentThrottle = 0xFFFF0051,
        AlertMessage = 0xFFFF0086,
        AgentAlertMessage = 0xFFFF0087,
        ChatFromSimulator = 0xFFFF008B,
        RegionHandshake = 0xFFFF0094,
        RegionHandshakeReply = 0xFFFF0095,
        KickUser = 0xFFFF00A3,
        CompleteAgentMovement = 0xFFFF00F9,
        AgentMovementComplete = 0xFFFF00FA,
        LogoutRequest = 0xFFFF00FC,
        LogoutReply = 0xFFFF00FD,
        ImprovedInstantMessage = 0xFFFF00FE,
        PacketAck = 0xFFFFFFFB,
        CloseCircuit = 0xFFFFFFFD,
    }

    [Flags]
    public enum PacketFlags : byte
    {
        None = 0,
        AppendedAcks = 0x10,
        Resent = 0x20,
        Reliable = 0x40,
        ZeroCoded = 0x80,
    }

    public sealed record Packet(MessageId Message, uint Sequence, byte[] Body, PacketFlags Flags, uint[] Acks);
}
