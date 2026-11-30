using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        private const byte AddAtDefaultAttachmentPoint = 0x80;

        internal static byte[] GestureState(Guid agent, Guid session, Guid item, Guid? asset)
        {
            return GestureStateBatches(agent, session, [(item, asset)])[0];
        }

        /// <summary>
        /// Builds ActivateGestures/DeactivateGestures packets with multiple Data rows, starting a new packet
        /// once the viewer's 1200-byte send total is exceeded. Activate rows need an asset id; deactivate do not.
        /// </summary>
        internal static IReadOnlyList<byte[]> GestureStateBatches(Guid agent, Guid session, IReadOnlyList<(Guid Item, Guid? Asset)> gestures)
        {
            ArgumentNullException.ThrowIfNull(gestures);
            if (gestures.Count == 0)
            {
                return Array.Empty<byte[]>();
            }

            const int BaseSize = AgentDataSize + sizeof(uint) + BlockCountSize;
            const int MaximumSendTotal = 1200;
            var packets = new List<byte[]>();
            var rows = new List<(Guid Item, Guid? Asset)>();
            var sendTotal = BaseSize;
            foreach (var gesture in gestures)
            {
                rows.Add(gesture);
                sendTotal += GuidSize + (gesture.Asset.HasValue ? GuidSize : 0) + sizeof(uint);
                if (sendTotal > MaximumSendTotal)
                {
                    packets.Add(BuildGestureState(agent, session, rows));
                    rows.Clear();
                    sendTotal = BaseSize;
                }
            }

            if (rows.Count > 0 || packets.Count == 0)
            {
                packets.Add(BuildGestureState(agent, session, rows));
            }

            return packets;
        }

        private static byte[] BuildGestureState(Guid agent, Guid session, IReadOnlyList<(Guid Item, Guid? Asset)> gestures)
        {
            var assetBytes = gestures.Sum(gesture => gesture.Asset.HasValue ? GuidSize : 0);
            var rowBytes = gestures.Count * (GuidSize + sizeof(uint)) + assetBytes;
            var body = AgentBody(agent, session, sizeof(uint) + BlockCountSize + rowBytes);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(0); // AgentData.Flags
            writer.BlockCount(checked((byte)gestures.Count)); // Data
            foreach (var gesture in gestures)
            {
                writer.Guid(gesture.Item);
                if (gesture.Asset is { } assetId)
                {
                    writer.Guid(assetId); // ActivateGestures only.
                }

                writer.UInt32(0); // Data.GestureFlags
            }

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
            return AttachInventoryObjects(agent, session, compound, [item])[0];
        }

        /// <summary>
        /// Builds RezMultipleAttachmentsFromInv packets with four ObjectData rows each, matching the viewer.
        /// HeaderData.TotalObjects is the whole compound count in every packet, not the packet's row count.
        /// </summary>
        internal static IReadOnlyList<byte[]> AttachInventoryObjects(Guid agent, Guid session, Guid compound,
            IReadOnlyList<InventoryAttachment> items)
        {
            ArgumentNullException.ThrowIfNull(items);
            if (items.Count == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(items));
            }
            ArgumentOutOfRangeException.ThrowIfGreaterThan(items.Count, byte.MaxValue);
            const int ObjectsPerPacket = 4;
            var packets = new List<byte[]>((items.Count + ObjectsPerPacket - 1) / ObjectsPerPacket);
            for (var start = 0; start < items.Count; start += ObjectsPerPacket)
            {
                packets.Add(BuildAttachments(agent, session, compound, checked((byte)items.Count),
                    items.Skip(start).Take(ObjectsPerPacket).ToArray()));
            }

            return packets;
        }

        private static byte[] BuildAttachments(Guid agent, Guid session, Guid compound, byte totalObjects,
            IReadOnlyList<InventoryAttachment> items)
        {
            const int headerSize = GuidSize + 2 * sizeof(byte);
            const int objectRowSize = 2 * GuidSize + sizeof(byte) + 4 * sizeof(uint) + 2 * (sizeof(byte) + 1);
            var names = items.Select(item => AttachmentText(item.Name)).ToArray();
            var descriptions = items.Select(item => AttachmentText(item.Description)).ToArray();
            var body = AgentBody(agent, session, headerSize + BlockCountSize + items.Count * objectRowSize
                + names.Sum(name => name.Length) + descriptions.Sum(description => description.Length));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(compound);
            writer.UInt8(totalObjects); // HeaderData.TotalObjects across the compound message.
            writer.Bool(false); // FirstDetachAll
            writer.BlockCount(checked((byte)items.Count)); // ObjectData rows in this packet.
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                writer.Guid(item.ItemId);
                writer.Guid(item.OwnerId);
                writer.UInt8(item.AttachmentPoint);
                writer.UInt32(unchecked((uint)item.Flags));
                writer.UInt32(unchecked((uint)item.GroupMask));
                writer.UInt32(unchecked((uint)item.EveryoneMask));
                writer.UInt32(unchecked((uint)item.NextOwnerMask));
                writer.TerminatedUtf8String8(names[index]);
                writer.TerminatedUtf8String8(descriptions[index]);
            }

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

    internal sealed record InventoryAttachment(Guid ItemId, Guid OwnerId, int Flags, int GroupMask, int EveryoneMask, int NextOwnerMask, string Name, string Description)
    {
        /// <summary>AttachmentPt byte; 0x80 is the viewer's add-at-default-point flag and the default here.</summary>
        public byte AttachmentPoint { get; init; } = 0x80;
    }
}
