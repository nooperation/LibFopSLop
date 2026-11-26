using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        private const byte AddAtDefaultAttachmentPoint = 0x80;

        internal static byte[] GestureState(Guid agent, Guid session, Guid item, Guid? asset)
        {
            const int fixedFields = sizeof(uint) + BlockCountSize + GuidSize + sizeof(uint);
            var assetBytes = asset.HasValue ? GuidSize : 0;
            var body = AgentBody(agent, session, fixedFields + assetBytes);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(0); // AgentData.Flags
            writer.BlockCount(1); // Data
            writer.Guid(item);
            if (asset is { } assetId)
            {
                writer.Guid(assetId); // ActivateGestures only.
            }

            writer.UInt32(0); // Data.GestureFlags
            return body;
        }

        internal static byte[] DetachInventoryAttachment(Guid agent, Guid item)
        {
            var body = new byte[2 * GuidSize];
            var writer = new FieldWriter(body);
            writer.Guid(agent);
            writer.Guid(item);
            return body;
        }

        internal static byte[] AttachInventoryObject(Guid agent, Guid session, Guid compound, InventoryAttachment item)
        {
            var name = AttachmentText(item.Name);
            var description = AttachmentText(item.Description);
            const int headerSize = GuidSize + 2 * sizeof(byte);
            const int objectRowSize = 2 * GuidSize + sizeof(byte) + 4 * sizeof(uint) + 2 * (sizeof(byte) + 1);
            const byte objectCount = 1;
            var body = AgentBody(agent, session, headerSize + BlockCountSize + objectRowSize + name.Length + description.Length);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(compound);
            writer.UInt8(objectCount); // HeaderData.TotalObjects across the compound message.
            writer.Bool(false); // FirstDetachAll
            writer.BlockCount(objectCount); // ObjectData rows in this packet.
            writer.Guid(item.ItemId);
            writer.Guid(item.OwnerId);
            writer.UInt8(AddAtDefaultAttachmentPoint);
            writer.UInt32(unchecked((uint)item.Flags));
            writer.UInt32(unchecked((uint)item.GroupMask));
            writer.UInt32(unchecked((uint)item.EveryoneMask));
            writer.UInt32(unchecked((uint)item.NextOwnerMask));
            writer.TerminatedUtf8String8(name);
            writer.TerminatedUtf8String8(description);
            return body;
        }

        private static byte[] AttachmentText(string value)
        {
            var bytes = new byte[byte.MaxValue - 1]; // Reserve one byte for the NUL terminator.
            var terminator = value.IndexOf('\0');
            var text = terminator < 0 ? value.AsSpan() : value.AsSpan(0, terminator);
            Encoding.UTF8.GetEncoder().Convert(text, bytes, true, out _, out var written, out _);
            return bytes[..written];
        }
    }

    internal sealed record InventoryAttachment(Guid ItemId, Guid OwnerId, int Flags, int GroupMask, int EveryoneMask, int NextOwnerMask, string Name, string Description);
}
