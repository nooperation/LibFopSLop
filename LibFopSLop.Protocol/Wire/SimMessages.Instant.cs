using System.Buffers.Binary;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    public enum InstantDialog : byte
    {
        Direct = 0,
        GroupInvitation = 3,
        InventoryOffered = 4,
        InventoryAccepted = 5,
        InventoryDeclined = 6,
        TaskInventoryOffered = 9,
        TaskInventoryAccepted = 10,
        TaskInventoryDeclined = 11,
        GroupChatStart = 15,
        SessionMessage = 17,
        SessionLeave = 18,
        ObjectMessage = 19,
        DoNotDisturb = 20,
        TeleportOffer = 22,
        TeleportDeclined = 24,
        TeleportRequest = 26,
        ObjectAlert = 31,
        GroupNotice = 32,
        GroupNoticeInventoryAccepted = 33,
        GroupNoticeInventoryDeclined = 34,
        GroupNoticeRequested = 37,
        GroupInvitationAccept = 35,
        GroupInvitationDecline = 36,
        FriendshipOffered = 38,
        FriendshipAccepted = 39,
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
        private const int InstantFixedSize = 103;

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

        public static byte[] InstantMessage(Guid agent, Guid session, SimInstantMessage message) => InstantMessage(agent, session, message, [0]);

        internal static byte[] InstantMessage(Guid agent, Guid session, SimInstantMessage message, ReadOnlySpan<byte> bucket)
        {
            var nameLength = Encoding.UTF8.GetByteCount(message.SenderName) + 1;
            var textLength = message.Text.Length == 0 ? 0 : Encoding.UTF8.GetByteCount(message.Text) + 1;
            if (nameLength > byte.MaxValue || textLength > MaxChatUtf8Bytes + 1 || bucket.Length > ushort.MaxValue)
            {
                throw new ArgumentException("Instant message exceeds the wire field limits.", nameof(message));
            }

            var body = AgentBody(agent, session, InstantFixedSize - AgentDataSize + 1 + nameLength + 2 + textLength + 7 + bucket.Length);
            WriteGuid(body.AsSpan(33), message.Recipient);
            body[82] = (byte)message.Dialog;
            WriteGuid(body.AsSpan(83), message.Conversation);
            body[103] = (byte)nameLength;
            Encoding.UTF8.GetBytes(message.SenderName, body.AsSpan(104));
            var textPrefix = 104 + nameLength;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(textPrefix), (ushort)textLength);
            Encoding.UTF8.GetBytes(message.Text, body.AsSpan(textPrefix + 2));
            var bucketPrefix = textPrefix + 2 + textLength;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(bucketPrefix), (ushort)bucket.Length);
            bucket.CopyTo(body.AsSpan(bucketPrefix + 2));
            return body;
        }

        internal static byte[] FriendshipResponse(Guid agent, Guid session, Guid transaction, Guid? callingCards)
        {
            var body = GroupRequest(agent, session, transaction);
            if (callingCards is not { } folder)
            {
                return body;
            }

            Array.Resize(ref body, 65);
            body[48] = 1;
            WriteGuid(body.AsSpan(49), folder);
            return body;
        }

        public static bool TryReadInstantMessage(ReadOnlySpan<byte> body, out SimInstantMessage message) => TryReadInstantMessage(body, out message, out _);

        public static bool TryReadInstantMessage(ReadOnlySpan<byte> body, out SimInstantMessage message, out ReadOnlySpan<byte> bucket)
        {
            message = default;
            bucket = default;
            var fields = body;
            if (!TryReadField(ref body, InstantFixedSize, 1, out var name) || !TryReadField(ref body, 0, 2, out var text) || !TryReadField(ref body, 0, 2, out var bucketField))
            {
                return false;
            }

            var bucketOffset = fields.Length - body.Length - bucketField.Length;
            if (!body.IsEmpty)
            {
                if (body.Length < sizeof(uint))
                {
                    return false;
                }

                body = body[sizeof(uint)..];
                if (!body.IsEmpty)
                {
                    var count = body[0];
                    body = body[1..];
                    for (var i = 0; i < count; i++)
                    {
                        if (!TryReadField(ref body, 0, 2, out _))
                        {
                            return false;
                        }
                    }
                }
            }

            if (!body.IsEmpty)
            {
                return false;
            }

            var timestamp = BinaryPrimitives.ReadUInt32LittleEndian(fields[99..]);
            message = new(ReadGuid(fields), ReadGuid(fields[33..]), ReadGuid(fields[83..]), (InstantDialog)fields[82], ReadString(name), ReadString(text), fields[32] != 0)
            {
                IsOffline = fields[81] == 1,
                SentAt = timestamp == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(timestamp),
            };
            bucket = fields.Slice(bucketOffset, bucketField.Length);
            return true;
        }

        internal static byte[] StartLure(Guid agent, Guid session, Guid target, string text)
        {
            var length = GroupStringLength(text);
            var body = AgentBody(agent, session, 19 + length);
            var tail = WriteGroupString(body.AsSpan(33), text, 1);
            tail[0] = 1;
            WriteGuid(tail[1..], target);
            return body;
        }
    }
}
