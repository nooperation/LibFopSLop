namespace LibFopSLop.Protocol.Wire
{
    public enum MessageId : uint
    {
        StartPingCheck = 0x01,
        CompletePingCheck = 0x02,
        AgentUpdate = 0x04,
        AgentAnimation = 0x05,
        ObjectUpdate = 0x0C,
        ObjectUpdateCompressed = 0x0D,
        ImprovedTerseObjectUpdate = 0x0F,
        KillObject = 0x10,
        AvatarAnimation = 0x14,
        UpdateCreateInventoryItem = 0xFFFF010B,
        MoveInventoryItem = 0xFFFF010C,
        CopyInventoryItem = 0xFFFF010D,
        BulkUpdateInventory = 0xFFFF0119,
        UseCircuitCode = 0xFFFF0003,
        ChatFromViewer = 0xFFFF0050,
        AgentThrottle = 0xFFFF0051,
        AgentHeightWidth = 0xFFFF0053,
        SetAlwaysRun = 0xFFFF0058,
        AlertMessage = 0xFFFF0086,
        AgentAlertMessage = 0xFFFF0087,
        ChatFromSimulator = 0xFFFF008B,
        ObjectDetach = 0xFFFF0071,
        RegionHandshake = 0xFFFF0094,
        RegionHandshakeReply = 0xFFFF0095,
        AvatarAppearance = 0xFFFF009E,
        KickUser = 0xFFFF00A3,
        CompleteAgentMovement = 0xFFFF00F9,
        AgentMovementComplete = 0xFFFF00FA,
        LogoutRequest = 0xFFFF00FC,
        LogoutReply = 0xFFFF00FD,
        ImprovedInstantMessage = 0xFFFF00FE,
        LeaveGroupRequest = 0xFFFF015B,
        LeaveGroupReply = 0xFFFF015C,
        InviteGroupRequest = 0xFFFF015D,
        ActivateGroup = 0xFFFF0170,
        GroupRoleDataRequest = 0xFFFF0173,
        GroupRoleDataReply = 0xFFFF0174,
        GroupTitlesRequest = 0xFFFF0177,
        GroupTitlesReply = 0xFFFF0178,
        ActivateGestures = 0xFFFF013C,
        DeactivateGestures = 0xFFFF013D,
        RezMultipleAttachmentsFromInv = 0xFFFF018C,
        DetachAttachmentIntoInv = 0xFFFF018D,
        AgentDataUpdateRequest = 0xFFFF0182,
        AgentDataUpdate = 0xFFFF0183,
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
