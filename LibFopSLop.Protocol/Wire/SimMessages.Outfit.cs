using System.Buffers.Binary;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] GestureState(Guid agent, Guid session, Guid item, Guid? asset)
        {
            var body = new byte[asset.HasValue ? 73 : 57];
            WriteGuid(body, agent);
            WriteGuid(body.AsSpan(16), session);
            body[36] = 1;
            WriteGuid(body.AsSpan(37), item);
            if (asset is { } assetId)
            {
                WriteGuid(body.AsSpan(53), assetId);
            }

            return body;
        }

        internal static byte[] DetachInventoryAttachment(Guid agent, Guid item)
        {
            var body = new byte[32];
            WriteGuid(body, agent);
            WriteGuid(body.AsSpan(16), item);
            return body;
        }

        internal static byte[] AttachInventoryObject(Guid agent, Guid session, Guid compound, InventoryAttachment item)
        {
            var name = AttachmentText(item.Name);
            var description = AttachmentText(item.Description);
            var body = new byte[104 + name.Length + description.Length];
            WriteGuid(body, agent);
            WriteGuid(body.AsSpan(16), session);
            WriteGuid(body.AsSpan(32), compound);
            body[48] = 1;
            body[50] = 1;
            WriteGuid(body.AsSpan(51), item.ItemId);
            WriteGuid(body.AsSpan(67), item.OwnerId);
            body[83] = 0x80;
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(84), item.Flags);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(88), item.GroupMask);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(92), item.EveryoneMask);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(96), item.NextOwnerMask);
            body[100] = (byte)(name.Length + 1);
            name.CopyTo(body.AsSpan(101));
            body[102 + name.Length] = (byte)(description.Length + 1);
            description.CopyTo(body.AsSpan(103 + name.Length));
            return body;
        }

        private static byte[] AttachmentText(string value)
        {
            var bytes = new byte[254];
            var terminator = value.IndexOf('\0');
            var text = terminator < 0 ? value.AsSpan() : value.AsSpan(0, terminator);
            Encoding.UTF8.GetEncoder().Convert(text, bytes, true, out _, out var written, out _);
            return bytes[..written];
        }
    }

    internal sealed record InventoryAttachment(Guid ItemId, Guid OwnerId, int Flags, int GroupMask, int EveryoneMask, int NextOwnerMask, string Name, string Description);
}
