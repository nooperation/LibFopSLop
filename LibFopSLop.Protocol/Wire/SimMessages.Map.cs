namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimMapRegion(ushort X, ushort Y, string Name, byte Access, uint Flags, byte WaterHeight, byte Agents, Guid ImageId);

    /// <summary>One MapItemReply row; X and Y are global grid coordinates in metres and Extra carries the type-specific value.</summary>
    public sealed record SimMapItem(uint X, uint Y, Guid Id, int Extra, int Extra2, string Name)
    {
        public override string ToString()
        {
            return nameof(SimMapItem);
        }
    }
    public static partial class SimMessages
    {
        public const uint NamedRegionMapLayer = 2;

        public static byte[] RequestNamedRegion(Guid agentId, Guid sessionId, string name)
        {
            const uint OrdinaryEstateId = 0;
            const bool Godlike = false;
            var body = AgentBody(agentId, sessionId, 2 * sizeof(uint) + sizeof(byte) + sizeof(byte) + StringPayloadSize(name));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(NamedRegionMapLayer);
            writer.UInt32(OrdinaryEstateId);
            writer.Bool(Godlike);
            writer.String8(name);
            return body;
        }

        /// <summary>MapBlockRequest (Low 407): a world-map range or a single-region existence check.</summary>
        internal static byte[] MapBlockRequest(Guid agent, Guid session, uint flags, ushort minX, ushort minY, ushort maxX, ushort maxY)
        {
            const uint OrdinaryEstateId = 0;
            const bool Godlike = false;
            var body = AgentBody(agent, session, 2 * sizeof(uint) + sizeof(byte) + 4 * sizeof(ushort));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(flags);
            writer.UInt32(OrdinaryEstateId);
            writer.Bool(Godlike);
            // PositionData template order is MinX, MaxX, MinY, MaxY.
            writer.UInt16(minX);
            writer.UInt16(maxX);
            writer.UInt16(minY);
            writer.UInt16(maxY);
            return body;
        }

        public static bool TryReadMapRegions(ReadOnlySpan<byte> body, out Guid agentId, out uint flags, out SimMapRegion[] regions)
        {
            regions = [];
            flags = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out agentId) == false || reader.TryUInt32(out flags) == false || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var entries = new SimMapRegion[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryUInt16(out var x) == false
                    || reader.TryUInt16(out var y) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryUInt8(out var access) == false
                    || reader.TryUInt32(out var regionFlags) == false
                    || reader.TryUInt8(out var waterHeight) == false
                    || reader.TryUInt8(out var agents) == false
                    || reader.TryGuid(out var imageId) == false)
                {
                    return false;
                }

                entries[index] = new SimMapRegion(x, y, name, access, regionFlags, waterHeight, agents, imageId);
            }
            if (reader.AtEnd == false)
            {
                return false;
            }

            regions = entries;
            return true;
        }
        /// <summary>
        /// MapItemRequest (Low 410): the viewer map layers ask for telehubs, events, land for sale, classifieds or agent
        /// locations. The region handle only matters for agent locations; the viewer notes every other type is a grid query.
        /// </summary>
        internal static byte[] MapItemRequest(Guid agent, Guid session, uint flags, uint estateId, bool godlike,
            uint itemType, ulong regionHandle)
        {
            var body = AgentBody(agent, session, 2 * sizeof(uint) + sizeof(byte) + sizeof(uint) + sizeof(ulong));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(flags);
            writer.UInt32(estateId);
            writer.Bool(godlike);
            writer.UInt32(itemType);
            writer.UInt64(regionHandle);
            return body;
        }

        internal static bool TryReadMapItemReply(ReadOnlySpan<byte> body, out Guid agentId, out uint flags, out uint itemType,
            out IReadOnlyList<SimMapItem> items)
        {
            agentId = default;
            flags = 0;
            itemType = 0;
            items = Array.Empty<SimMapItem>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false
                || reader.TryUInt32(out var readFlags) == false
                || reader.TryUInt32(out var readType) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimMapItem[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryUInt32(out var x) == false
                    || reader.TryUInt32(out var y) == false
                    || reader.TryGuid(out var id) == false
                    || reader.TryInt32(out var extra) == false
                    || reader.TryInt32(out var extra2) == false
                    || reader.TryString8(out var name) == false)
                {
                    return false;
                }

                rows[index] = new SimMapItem(x, y, id, extra, extra2, name);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agentId = readAgent;
            flags = readFlags;
            itemType = readType;
            items = Array.AsReadOnly(rows);
            return true;
        }
    }
}