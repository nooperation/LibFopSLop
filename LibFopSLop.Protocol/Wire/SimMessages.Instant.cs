using System.Numerics;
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
            return BuildInstantMessage(agent, session, message, bucket, default, hasMetadata: false);
        }

        internal static byte[] InstantMessage(Guid agent, Guid session, SimInstantMessage message, ReadOnlySpan<byte> bucket,
            ReadOnlySpan<byte> metadata)
        {
            return BuildInstantMessage(agent, session, message, bucket, metadata, hasMetadata: true);
        }

        private static byte[] BuildInstantMessage(Guid agent, Guid session, SimInstantMessage message, ReadOnlySpan<byte> bucket,
            ReadOnlySpan<byte> metadata, bool hasMetadata)
        {
            var nameLength = StringPayloadSize(message.SenderName, terminateEmpty: true);
            var textLength = StringPayloadSize(message.Text);
            if (nameLength > byte.MaxValue || textLength > MaxChatUtf8Bytes + 1 || bucket.Length > ushort.MaxValue
                || metadata.Length > ushort.MaxValue)
            {
                throw new ArgumentException("Instant message exceeds the wire field limits.", nameof(message));
            }

            var fixedBytes = InstantMessageFixedFields + sizeof(byte) + 2 * sizeof(ushort) + sizeof(uint) + BlockCountSize
                + (hasMetadata ? sizeof(ushort) + metadata.Length : 0);
            var body = AgentBody(agent, session, fixedBytes + nameLength + textLength + bucket.Length);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Bool(false); // FromGroup: outbound resident message
            writer.Guid(message.Recipient);
            writer.UInt32(0); // ParentEstateID
            writer.Guid(Guid.Empty); // RegionID
            writer.Vector(default); // Position
            writer.UInt8(message.IsOffline ? OfflineInstantMessage : OnlineInstantMessage);
            writer.UInt8((byte)message.Dialog);
            writer.Guid(message.Conversation);
            writer.UInt32(0); // Timestamp: assigned by the service
            writer.String8(message.SenderName, terminateEmpty: true);
            writer.String16(message.Text);
            writer.Binary16(bucket);
            writer.UInt32(0); // EstateBlock.EstateID
            writer.BlockCount(hasMetadata ? (byte)1 : (byte)0); // MetaData
            if (hasMetadata)
            {
                writer.Binary16(metadata);
            }

            return body;
        }

        /// <summary>
        /// Builds the ImprovedInstantMessage-shaped row the viewer feeds into processNewMessage for a ReadOfflineMsgs
        /// entry (llimprocessing.cpp:1680-1708). AgentData carries the sender and an empty session.
        /// </summary>
        internal static byte[] OfflineInstantMessageBody(SimInstantMessage message, ReadOnlySpan<byte> bucket, uint parentEstateId,
            Guid regionId, Vector3 position, uint timestamp)
        {
            var nameLength = StringPayloadSize(message.SenderName, terminateEmpty: true);
            var textLength = StringPayloadSize(message.Text);
            if (nameLength > byte.MaxValue || textLength > MaxChatUtf8Bytes + 1 || bucket.Length > ushort.MaxValue)
            {
                throw new ArgumentException("Offline instant message exceeds the wire field limits.", nameof(message));
            }

            const int fixedBytes = InstantMessageFixedFields + sizeof(byte) + 2 * sizeof(ushort) + sizeof(uint) + BlockCountSize;
            var body = AgentBody(message.Sender, Guid.Empty, fixedBytes + nameLength + textLength + bucket.Length);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Bool(message.FromGroup);
            writer.Guid(message.Recipient);
            writer.UInt32(parentEstateId);
            writer.Guid(regionId);
            writer.Vector(position);
            writer.UInt8(message.IsOffline ? OfflineInstantMessage : OnlineInstantMessage);
            writer.UInt8((byte)message.Dialog);
            writer.Guid(message.Conversation);
            writer.UInt32(timestamp);
            writer.String8(message.SenderName, terminateEmpty: true);
            writer.String16(message.Text);
            writer.Binary16(bucket);
            writer.UInt32(parentEstateId); // EstateBlock.EstateID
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
            return TryReadInstantMessage(body, out message, out bucket, out _);
        }

        /// <summary>Reads the first MetaData block (binary LLSD) when present; the viewer decodes only block zero.</summary>
        public static bool TryReadInstantMessage(ReadOnlySpan<byte> body, out SimInstantMessage message, out ReadOnlySpan<byte> bucket,
            out ReadOnlySpan<byte> metadata)
        {
            message = default;
            bucket = default;
            metadata = default;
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
                || reader.TryBinary16Data(out var bucketData) == false)
            {
                return false;
            }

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
                        if (reader.TryBinary16Data(out var metadataRow) == false)
                        {
                            return false;
                        }

                        if (i == 0)
                        {
                            metadata = metadataRow;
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
            bucket = bucketData;
            return true;
        }

        /// <summary>Parsed lure binary bucket: global region origin, region-local position/look-at and content rating.</summary>
        internal readonly record struct SimLureBucket(ulong RegionHandle, Vector3 Position, Vector3 LookAt, byte RegionAccess);

        /// <summary>
        /// Parses the viewer's lure bucket ("gx|gy|rx|ry|rz|lx|ly|lz|access"). Region access is 42 for "A", 21 for
        /// "M", 13 for "PG" and SIM_ACCESS_MIN for an absent or unknown token.
        /// </summary>
        internal static bool TryReadLureBucket(ReadOnlySpan<byte> bucket, out SimLureBucket lure)
        {
            lure = default;
            var text = System.Text.Encoding.UTF8.GetString(bucket).TrimEnd('\0');
            var parts = text.Split('|');
            if (parts.Length < 8)
            {
                return false;
            }

            Span<int> values = stackalloc int[8];
            for (var index = 0; index < values.Length; index++)
            {
                if (int.TryParse(parts[index], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture,
                        out values[index]) == false)
                {
                    return false;
                }
            }

            var access = parts.Length > 8 ? parts[8].Trim() switch
            {
                "A" => (byte)42,
                "M" => (byte)21,
                "PG" => (byte)13,
                _ => (byte)0,
            } : (byte)0;
            lure = new SimLureBucket(((ulong)(uint)values[0] << 32) | (uint)values[1],
                new Vector3(values[2], values[3], values[4]), new Vector3(values[5], values[6], values[7]), access);
            return true;
        }

        internal static byte[] StartLure(Guid agent, Guid session, Guid target, string text)
        {
            return StartLure(agent, session, [target], text);
        }

        internal static byte[] StartLure(Guid agent, Guid session, IReadOnlyList<Guid> targets, string text)
        {
            ArgumentNullException.ThrowIfNull(targets);
            ArgumentNullException.ThrowIfNull(text);
            if (targets.Count is 0 or > 250)
            {
                throw new ArgumentOutOfRangeException(nameof(targets), "StartLure accepts 1-250 recipients.");
            }
            if (targets.Any(target => target == Guid.Empty))
            {
                throw new ArgumentException("StartLure recipients cannot be empty.", nameof(targets));
            }

            var fixedFields = sizeof(byte) + sizeof(byte) + BlockCountSize + targets.Count * GuidSize;
            var body = AgentBody(agent, session, fixedFields + StringPayloadSize(text));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt8(NormalLure);
            writer.String8(text);
            writer.BlockCount(checked((byte)targets.Count)); // TargetData
            foreach (var target in targets)
            {
                writer.Guid(target);
            }

            return body;
        }
    }
}
