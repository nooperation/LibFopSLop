using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] CopyInventoryItem(Guid agent, Guid session, uint callback, Guid owner, Guid item, Guid destination)
        {
            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) + 3 * GuidSize + sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1); // InventoryData
            writer.UInt32(callback);
            writer.Guid(owner);
            writer.Guid(item);
            writer.Guid(destination);
            writer.String8(string.Empty); // NewName: keep the original name.
            return body;
        }

        internal static byte[] MoveInventoryItem(Guid agent, Guid session, Guid item, Guid destination, bool stamp)
        {
            var body = AgentBody(agent, session, sizeof(byte) + BlockCountSize + 2 * GuidSize + sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Bool(stamp);
            writer.BlockCount(1); // InventoryData
            writer.Guid(item);
            writer.Guid(destination);
            writer.String8(string.Empty); // NewName: keep the original name.
            return body;
        }

        internal static bool TryReadInventoryCopyReplies(ReadOnlySpan<byte> body, Guid agent, bool bulk, out InventoryCopyReply[] replies)
        {
            replies = [];
            if (body.Length < 33 || ReadGuid(body) != agent)
            {
                return false;
            }

            if (bulk == false && body[16] != 1)
            {
                return false;
            }

            var remaining = body[(bulk ? 32 : 33)..];
            if (bulk == true)
            {
                var folders = remaining[0];
                remaining = remaining[1..];
                for (var index = 0; index < folders; index++)
                {
                    if (remaining.Length < 34 || remaining.Length < 34 + remaining[33])
                    {
                        return false;
                    }

                    remaining = remaining[(34 + remaining[33])..];
                }
            }

            if (remaining.IsEmpty == true)
            {
                return false;
            }

            var entries = new InventoryCopyReply[remaining[0]];
            remaining = remaining[1..];
            for (var index = 0; index < entries.Length; index++)
            {
                const int nameLengthOffset = 132;
                if (remaining.Length <= nameLengthOffset)
                {
                    return false;
                }

                var descriptionLengthOffset = nameLengthOffset + 1 + remaining[nameLengthOffset];
                if (remaining.Length <= descriptionLengthOffset)
                {
                    return false;
                }

                var end = descriptionLengthOffset + 1 + remaining[descriptionLengthOffset] + 8;
                if (remaining.Length < end)
                {
                    return false;
                }

                var callback = BinaryPrimitives.ReadUInt32LittleEndian(remaining[(bulk ? 16 : 32)..]);
                entries[index] = new InventoryCopyReply(callback, ReadGuid(remaining), ReadGuid(remaining[(bulk ? 20 : 16)..]));
                remaining = remaining[end..];
            }

            if (remaining.IsEmpty == false)
            {
                return false;
            }

            replies = entries;
            return true;
        }
    }

    internal readonly record struct InventoryCopyReply(uint Callback, Guid ItemId, Guid FolderId);
}
