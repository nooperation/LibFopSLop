namespace LibFopSLop.Protocol.Wire
{
    /// <summary>EInstantMessage from llimprocessing.h; values and names follow the viewer.</summary>
    public enum InstantDialog : byte
    {
        Direct = 0,
        MessageBox = 1,
        GroupInvitation = 3,
        InventoryOffered = 4,
        InventoryAccepted = 5,
        InventoryDeclined = 6,
        GroupVote = 7,
        GroupMessageDeprecated = 8,
        TaskInventoryOffered = 9,
        TaskInventoryAccepted = 10,
        TaskInventoryDeclined = 11,
        NewUserDefault = 12,
        SessionInvite = 13,
        SessionP2PInvite = 14,
        GroupChatStart = 15,
        SessionConferenceStart = 16,
        SessionMessage = 17,
        SessionLeave = 18,
        ObjectMessage = 19,
        DoNotDisturb = 20,
        ConsoleAndChatHistory = 21,
        TeleportOffer = 22,
        TeleportAccepted = 23,
        TeleportDeclined = 24,
        GodlikeTeleportOffer = 25,
        TeleportRequest = 26,
        GroupElectionDeprecated = 27,
        GotoUrl = 28,
        ObjectAlert = 31,
        GroupNotice = 32,
        GroupNoticeInventoryAccepted = 33,
        GroupNoticeInventoryDeclined = 34,
        GroupNoticeRequested = 37,
        GroupInvitationAccept = 35,
        GroupInvitationDecline = 36,
        FriendshipOffered = 38,
        FriendshipAccepted = 39,
        FriendshipDeclinedDeprecated = 40,
        TypingStart = 41,
        TypingStop = 42,
    }

    public readonly record struct SimInstantMessage(Guid Sender, Guid Recipient, Guid Conversation, InstantDialog Dialog, string SenderName, string Text, bool FromGroup)
    {
        public bool IsOffline { get; init; }
        public DateTimeOffset? SentAt { get; init; }
    }

    public static partial class SimMessages
    {
        private const byte OnlineInstantMessage = 0;
        private const byte OfflineInstantMessage = 1;
        private const byte NormalLure = 0;
        private const int InstantMessageFixedFields = sizeof(byte) + GuidSize + sizeof(uint) + GuidSize + VectorSize + 2 * sizeof(byte) + GuidSize + sizeof(uint);

        public static Guid DirectConversation(Guid agent, Guid recipient)
        {
            if (agent == recipient)
            {
                return agent;
            }

            Span<byte> left = stackalloc byte[GuidSize];
            Span<byte> right = stackalloc byte[GuidSize];
            WriteGuid(left, agent);
            WriteGuid(right, recipient);
            for (var i = 0; i < left.Length; i++)
            {
                left[i] ^= right[i];
            }

            return ReadGuid(left);
        }

        public static byte[] InstantMessage(Guid agent, Guid session, SimInstantMessage message)
        {
            return InstantMessage(agent, session, message, [0]);
        }

        internal static byte[] InstantMessage(Guid agent, Guid session, SimInstantMessage message, ReadOnlySpan<byte> bucket)
        {
            var nameLength = StringPayloadSize(message.SenderName, terminateEmpty: true);
            var textLength = StringPayloadSize(message.Text);
            if (nameLength > byte.MaxValue || textLength > MaxChatUtf8Bytes + 1 || bucket.Length > ushort.MaxValue)
            {
                throw new ArgumentException("Instant message exceeds the wire field limits.", nameof(message));
            }

            const int fixedBytes = InstantMessageFixedFields + sizeof(byte) + 2 * sizeof(ushort) + sizeof(uint) + BlockCountSize;
            var body = AgentBody(agent, session, fixedBytes + nameLength + textLength + bucket.Length);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Bool(false); // FromGroup: outbound resident message
            writer.Guid(message.Recipient);
            writer.UInt32(0); // ParentEstateID
            writer.Guid(Guid.Empty); // RegionID
            writer.Vector(default); // Position
            writer.UInt8(OnlineInstantMessage);
            writer.UInt8((byte)message.Dialog);
            writer.Guid(message.Conversation);
            writer.UInt32(0); // Timestamp: assigned by the service
            writer.String8(message.SenderName, terminateEmpty: true);
            writer.String16(message.Text);
            writer.Binary16(bucket);
            writer.UInt32(0); // EstateBlock.EstateID
            writer.BlockCount(0); // MetaData
            return body;
        }

        internal static byte[] FriendshipResponse(Guid agent, Guid session, Guid transaction, Guid? callingCards)
        {
            var folderBytes = callingCards.HasValue ? BlockCountSize + GuidSize : 0;
            var body = AgentBody(agent, session, GuidSize + folderBytes);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(transaction);
            if (callingCards is { } folder)
            {
                writer.BlockCount(1); // FolderData is present only on AcceptFriendship.
                writer.Guid(folder);
            }

            return body;
        }

        public static bool TryReadInstantMessage(ReadOnlySpan<byte> body, out SimInstantMessage message)
        {
            return TryReadInstantMessage(body, out message, out _);
        }

        public static bool TryReadInstantMessage(ReadOnlySpan<byte> body, out SimInstantMessage message, out ReadOnlySpan<byte> bucket)
        {
            message = default;
            bucket = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var sender) == false
                || reader.TryGuid(out _) == false // SessionID
                || reader.TryBool(out var fromGroup) == false
                || reader.TryGuid(out var recipient) == false
                || reader.TryUInt32(out _) == false // ParentEstateID
                || reader.TryGuid(out _) == false // RegionID
                || reader.TrySkip(VectorSize) == false // Position
                || reader.TryUInt8(out var offline) == false
                || reader.TryUInt8(out var dialog) == false
                || reader.TryGuid(out var conversation) == false
                || reader.TryUInt32(out var timestamp) == false
                || reader.TryString8(out var name) == false
                || reader.TryString16(out var text) == false
                || reader.TryBinary16(out var bucketLength) == false)
            {
                return false;
            }

            var bucketOffset = body.Length - reader.Remaining - bucketLength;
            if (reader.AtEnd == false)
            {
                if (reader.TryUInt32(out _) == false) // EstateBlock.EstateID
                {
                    return false;
                }

                if (reader.TryBlockCount(out var count)) // Optional MetaData; no bytes means no block.
                {
                    for (var i = 0; i < count; i++)
                    {
                        if (reader.TryBinary16(out _) == false)
                        {
                            return false;
                        }
                    }
                }
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            message = new(sender, recipient, conversation, (InstantDialog)dialog, name, text, fromGroup)
            {
                IsOffline = offline == OfflineInstantMessage,
                SentAt = timestamp == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(timestamp),
            };
            bucket = body.Slice(bucketOffset, bucketLength);
            return true;
        }

        internal static byte[] StartLure(Guid agent, Guid session, Guid target, string text)
        {
            const int fixedFields = sizeof(byte) + sizeof(byte) + BlockCountSize + GuidSize;
            var body = AgentBody(agent, session, fixedFields + StringPayloadSize(text));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt8(NormalLure);
            writer.String8(text);
            writer.BlockCount(1); // TargetData
            writer.Guid(target);
            return body;
        }
    }
}
